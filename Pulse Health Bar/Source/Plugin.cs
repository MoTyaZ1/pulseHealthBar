using System;
using System.IO;
using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Plugins;
using Barotrauma.Sounds;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace PulseHealthBar
{
    public sealed class Plugin : IBarotraumaPlugin
    {
        private static Plugin active;
        private readonly PulseRhythm rhythm = new();
        private readonly PulseDisplay display = new();
        private Harmony harmony;
        private CharacterHealth owner;
        private GUIProgressBar mainBar, shadowBar;
        private RectTransform adjustedHolder;
        private Rectangle originalBounds, adjustedBounds;
        private string pulsePath;
        private SoundManager audioDevice;
        private Sound pulse;
        private bool warningPlaying;
        private double retrySoundAfter, soundLoadDeadline, retryDrawAfter;
        private bool soundErrorReported, drawErrorReported;
        private BaseSetting<bool> pulseSound;

        public void Init()
        {
            var package = NativeSettings.Init("Pulse Health Bar");
            pulseSound = NativeSettings.Toggle("PulseSound", "Description");
            NativeSettings.ImportLegacy();
            pulsePath = Path.Combine(package.Dir, "Audio", "Pulse.ogg");
            harmony = PluginServiceProvider.GetService<IHarmonyProvider>().GetHarmony();
        }

        public void OnContentLoaded()
        {
            if (active != null) return;
            try
            {
                harmony.PatchAll(typeof(Plugin).Assembly);
                active = this;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (active == this) { active = null; }
            harmony?.UnpatchSelf();
            harmony = null;
            ReleaseCharacter();
            ReleaseSound();
            audioDevice = null;
            display.Dispose();
        }

        private void ReleaseCharacter()
        {
            StopWarning();
            RestoreLayout();
            owner = null;
            mainBar = shadowBar = null;
            rhythm.Reset();
        }

        internal static Rectangle FitHealthBar(Rectangle bar, Rectangle icons, Rectangle portrait, int padding)
        {
            const int aspect = 4;
            int gap = Math.Max(1, padding / 5);
            int bottom = Math.Min(bar.Bottom, portrait.Top - gap);
            int availableHeight = bottom - icons.Bottom - gap;
            int height = Math.Min(bar.Width / aspect, Math.Min(bar.Height, availableHeight));
            if (height < 12) { return bar; }

            // Keep the right edge aligned with the portrait and the preview's 4:1 ratio.
            int width = height * aspect;
            return new Rectangle(bar.Right - width, bottom - height, width, height);
        }

        private void RestoreLayout()
        {
            if (adjustedHolder == null) { return; }
            if (adjustedHolder.AbsoluteOffset == adjustedBounds.Location && adjustedHolder.NonScaledSize == adjustedBounds.Size)
            {
                adjustedHolder.AbsoluteOffset = originalBounds.Location;
                adjustedHolder.NonScaledSize = originalBounds.Size;
            }
            adjustedHolder = null;
        }

        private void UpdateLayout(RectTransform holder)
        {
            if (adjustedHolder != holder) { RestoreLayout(); }
            if (holder == null) { return; }
            Rectangle bar = HUDLayoutSettings.HealthBarArea;
            // Only resize the vanilla holder. Its screen-space offset still follows the game's HUD state.
            if (holder.AbsoluteOffset != bar.Location || holder.NonScaledSize != bar.Size) { return; }
            Rectangle fit = FitHealthBar(bar, HUDLayoutSettings.HealthBarAfflictionArea,
                HUDLayoutSettings.BottomRightInfoArea, HUDLayoutSettings.Padding);
            if (fit == bar || fit.Height < 12) { return; }
            originalBounds = bar;
            adjustedBounds = fit;
            adjustedHolder = holder;
            holder.AbsoluteOffset = fit.Location;
            holder.NonScaledSize = fit.Size;
        }

        private const float AudioThreshold = 0.50f;
        private const double SoundRetrySeconds = 5.0;
        private const double SoundLoadTimeout = 10.0;

        private static bool LowHealthWarning(CharacterHealth health) =>
            !health.Character.IsDead && (health.Vitality <= 0f ||
                (health.MaxVitality > 0f && health.Vitality <= health.MaxVitality * AudioThreshold));

        private void ScheduleSoundRetry(string reason)
        {
            warningPlaying = false;
            retrySoundAfter = Timing.TotalTime + SoundRetrySeconds;
            if (soundErrorReported) { return; }
            soundErrorReported = true;
            NativeSettings.Log?.AddWarning($"[Pulse Health Bar] Audio unavailable, will retry: {reason}");
        }

        private bool ReleaseSound()
        {
            warningPlaying = false;
            try { pulse?.Dispose(); }
            catch (Exception ex)
            {
                ScheduleSoundRetry(ex.Message);
                // A failed Dispose may leave the sound registered. Retry cleanup before loading another.
                if (audioDevice == GameMain.SoundManager) { return false; }
            }
            pulse = null;
            return true;
        }

        private bool PrepareSound()
        {
            SoundManager device = GameMain.SoundManager;
            if (pulsePath == null || device == null || device.Disabled) { return false; }
            double now = Timing.TotalTime;
            if (device == audioDevice)
            {
                if (now < retrySoundAfter) { return false; }
                if (retrySoundAfter == 0 && pulse is { Disposed: false })
                {
                    if (!pulse.Loading) { return true; }
                    // A failed asynchronous Ogg decode can leave Loading set indefinitely.
                    if (now >= soundLoadDeadline)
                    {
                        ScheduleSoundRetry("Pulse.ogg loading timed out");
                        ReleaseSound();
                    }
                    return false;
                }
            }

            if (!ReleaseSound()) { return false; }
            audioDevice = device;
            retrySoundAfter = 0;
            try
            {
                pulse = device.LoadSound(pulsePath);
                if (pulse == null)
                {
                    ScheduleSoundRetry("LoadSound returned no sound");
                    return false;
                }
                soundLoadDeadline = now + SoundLoadTimeout;
                return !pulse.Loading && !pulse.Disposed;
            }
            catch (Exception ex)
            {
                ScheduleSoundRetry(ex.Message);
                return false;
            }
        }

        private void StopWarning()
        {
            if (!warningPlaying) { return; }
            warningPlaying = false;
            if (pulse == null || pulse.Disposed) { return; }
            try { pulse.Owner.KillChannels(pulse); }
            catch (Exception ex)
            {
                ScheduleSoundRetry(ex.Message);
                ReleaseSound();
            }
        }

        private bool PlayMonitorTone(CharacterHealth health)
        {
            if (pulse == null || pulse.Loading || pulse.Disposed || pulse.Owner.Disabled) { return false; }

            // Increase gain up to the critical threshold. Negative HP lowers the tone
            // as the reserve drains, keeping the warning audible even at a slow rate.
            float warningRange = health.MaxVitality * AudioThreshold;
            float severity = warningRange > 0f ? 1f - Math.Clamp(health.Vitality / warningRange, 0f, 1f) : 1f;
            float gain = MathHelper.Lerp(0.072f, 0.22f, severity);
            float reserve = health.Vitality < 0f ? PulseRhythm.CriticalReserve(health.Vitality, health.MinVitality) : 1f;
            float pitch = 0.82f + 0.18f * reserve;
            try
            {
                bool playing = pulse.Play(position: null, gain: gain, freqMult: pitch)?.IsPlaying == true;
                if (playing) { soundErrorReported = false; }
                return playing;
            }
            catch (Exception ex)
            {
                ScheduleSoundRetry(ex.Message);
                ReleaseSound();
                return false;
            }
        }

        private bool UpdateRhythm(CharacterHealth health, float deltaTime)
        {
            if (health.Character.IsDead) { rhythm.Reset(); return false; }
            return rhythm.Advance(deltaTime, PulseState.Read(health));
        }

        private void Update(CharacterHealth health, GUIProgressBar bar, GUIProgressBar shadow, float deltaTime)
        {
            if (health.Character != Character.Controlled) { return; }
            if (owner != health) { ReleaseCharacter(); }
            owner = health;
            mainBar = bar;
            shadowBar = shadow;
            UpdateLayout(bar?.RectTransform.Parent);
            bool crossedPeak = UpdateRhythm(health, deltaTime);
            if (pulseSound?.Value == false || !PrepareSound() || !LowHealthWarning(health) || rhythm.Bpm == 0)
            {
                StopWarning();
                return;
            }
            if (crossedPeak) { warningPlaying = PlayMonitorTone(health); }
        }

        // Only direct attacks count here. DamageLimb also runs for medication side effects.
        [HarmonyPatch(typeof(Character), nameof(Character.ApplyAttack))]
        private static class CombatHit
        {
            private static void Postfix(Character __instance, Character attacker, Attack attack, AttackResult __result)
            {
                if (attacker == null || attacker == __instance || __result.Damage <= 0.01f) { return; }
                var health = active?.owner;
                if (health == null || (health.Character != attacker && health.Character != __instance)) { return; }
                var category = attack?.SourceItem?.Prefab.Category ?? MapEntityCategory.None;
                if ((category & MapEntityCategory.Medical) != 0) { return; }
                active.rhythm.NoteHit(health.Character == __instance, __result.Damage / Math.Max(1f, health.MaxVitality));
            }
        }

        [HarmonyPatch(typeof(Projectile), nameof(Projectile.Use), new[] { typeof(Character), typeof(float) })]
        private static class WeaponFire
        {
            // Both hand-held guns and turrets set User before Use, which then clears it.
            private static void Prefix(Projectile __instance, out Character __state) => __state = __instance.User;

            private static void Postfix(Projectile __instance, Character __state, bool __result)
            {
                if (!__result || __state == null || __state != active?.owner?.Character) { return; }
                var category = __instance.Launcher?.Prefab.Category ?? MapEntityCategory.None;
                if ((category & (MapEntityCategory.Weapon | MapEntityCategory.Medical)) == MapEntityCategory.Weapon)
                {
                    active.rhythm.NoteShot(turret: (category & MapEntityCategory.Machine) != 0);
                }
            }
        }

        [HarmonyPatch("Barotrauma.Items.Components.MeleeWeapon", nameof(ItemComponent.Use))]
        private static class MeleeSwing
        {
            private static readonly Identifier MeleeTag = "meleeweapon".ToIdentifier();
            private static readonly Identifier WeaponTag = "weapon".ToIdentifier();

            private static void Prefix(bool ___hitting, out bool __state) => __state = ___hitting;

            private static void Postfix(ItemComponent __instance, Character character, bool ___hitting, bool __state)
            {
                // Use returns false even on a swing. Syringes and tools use this component too.
                if (__state || !___hitting || character == null || character != active?.owner?.Character) { return; }
                if ((__instance.Item.Prefab.Category & MapEntityCategory.Medical) == 0 &&
                    (__instance.Item.HasTag(MeleeTag) || __instance.Item.HasTag(WeaponTag)))
                {
                    active.rhythm.NoteSwing();
                }
            }
        }

        [HarmonyPatch(typeof(CharacterHealth), nameof(CharacterHealth.UpdateClientSpecific))]
        private static class HealthUpdate
        {
            private static void Postfix(CharacterHealth __instance, GUIProgressBar ___healthBar,
                GUIProgressBar ___healthBarShadow, float deltaTime) =>
                active?.Update(__instance, ___healthBar, ___healthBarShadow, deltaTime);
        }

        [HarmonyPatch(typeof(GUIProgressBar), "Draw")]
        private static class BarDraw
        {
            private static bool Prefix(GUIProgressBar __instance, SpriteBatch spriteBatch, GUIFrame ___frame, GUIFrame ___slider)
            {
                var mod = active;
                if (mod == null || (__instance != mod.mainBar && __instance != mod.shadowBar)) { return true; }
                // Both vanilla bars must survive when the replacement has nowhere to draw.
                if (mod.owner == null || mod.mainBar?.RectTransform.Parent is not RectTransform holder ||
                    !PulseDisplay.CanDraw(holder.Rect) || Timing.TotalTime < mod.retryDrawAfter) { return true; }

                if (__instance == mod.mainBar && __instance.Visible)
                {
                    try
                    {
                        mod.display.Draw(spriteBatch, holder.Rect, mod.owner, mod.rhythm,
                            __instance.State == GUIComponent.ComponentState.Hover);
                        mod.drawErrorReported = false;
                    }
                    catch (Exception ex)
                    {
                        mod.retryDrawAfter = Timing.TotalTime + 1.0;
                        if (!mod.drawErrorReported)
                        {
                            mod.drawErrorReported = true;
                            NativeSettings.Log.AddWarning($"[Pulse Health Bar] Using vanilla health bar: {ex.Message}");
                        }
                        return true;
                    }
                }
                // Vanilla ends Draw with these children hidden. They are also in the GUI update list.
                ___frame.Visible = ___slider.Visible = false;
                return false;
            }
        }

        [HarmonyPatch(typeof(CharacterHealth), "UpdateOxygenProjSpecific")]
        private static class OxygenHeartbeat
        {
            private static void Prefix(CharacterHealth __instance, float deltaTime, ref float ___timeUntilNextHeartbeatSound)
            {
                // Hypoxia has a separate, louder heartbeat. Defer that beat while our warning is playing.
                if (active != null && active.owner == __instance && active.pulseSound?.Value != false &&
                    active.retrySoundAfter == 0 && active.pulse is { Loading: false, Disposed: false } &&
                    active.audioDevice == GameMain.SoundManager && active.audioDevice is { Disabled: false } &&
                    (active.rhythm.Arrest || active.rhythm.Fibrillating || (active.warningPlaying && LowHealthWarning(__instance))))
                {
                    ___timeUntilNextHeartbeatSound = Math.Max(___timeUntilNextHeartbeatSound, deltaTime);
                }
            }
        }

        [HarmonyPatch(typeof(Character), "set_Controlled")]
        private static class ControlChange
        {
            private static void Postfix()
            {
                if (active?.owner != null && active.owner.Character != Character.Controlled) { active.ReleaseCharacter(); }
            }
        }
    }
}
