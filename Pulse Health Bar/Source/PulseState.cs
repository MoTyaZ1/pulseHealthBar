using System;
using Barotrauma;

namespace PulseHealthBar
{
    // Sample the controlled character once per update. All strengths below use game units.
    internal struct PulseState
    {
        internal bool Critical, Arrest, Fibrillation;
        internal float Adrenaline, Exertion;
        private float injury, reserve, oxygenLoss, bloodLoss, overdose, withdrawal, tachycardia;

        private static float Fraction(float value, float maximum) =>
            Math.Clamp(value / Math.Max(1f, maximum), 0f, 1f);

        internal static PulseState Read(CharacterHealth health)
        {
            float hp = health.Vitality;
            var state = new PulseState
            {
                Critical = hp <= 0f,
                injury = 1f - Fraction(hp, health.MaxVitality),
                reserve = hp < 0f ? PulseRhythm.CriticalReserve(hp, health.MinVitality) : 1f
            };
            foreach (var affliction in health.GetAllAfflictions())
            {
                float strength = affliction.Strength;
                if (strength <= 0f) { continue; }
                switch (affliction.Prefab.Identifier.Value)
                {
                    case "oxygenlow": state.oxygenLoss = Math.Max(state.oxygenLoss, strength); break;
                    case "bloodloss": state.bloodLoss = Math.Max(state.bloodLoss, strength); break;
                    case "opiateoverdose": state.overdose = Math.Max(state.overdose, strength); break;
                    case "opiatewithdrawal": state.withdrawal = Math.Max(state.withdrawal, strength); break;
                    case "adrenalinerush":
                        state.Adrenaline = Math.Max(state.Adrenaline, Fraction(strength, affliction.Prefab.MaxStrength));
                        break;
                    case "tachycardia":
                    case "increasedheartrate":
                        state.tachycardia = Math.Max(state.tachycardia, Fraction(strength, affliction.Prefab.MaxStrength));
                        break;
                    case "cardiacarrest":
                    case "heartremoved": state.Arrest |= strength >= 0.5f; break;
                    case "fibrillation": state.Fibrillation = true; break;
                }
            }
            if (!state.Critical && !state.Arrest && !state.Fibrillation)
            {
                state.Exertion = MovementDemand(health.Character);
            }
            return state;
        }

        private static float MovementDemand(Character character)
        {
            // Target movement excludes currents, being carried and the submarine's velocity.
            if (character.IsRagdolled || character.CurrentMovementSpeed < 0.1f || !character.CanMove) { return 0f; }
            bool fast = character.IsMovingFastWithoutSpeedMultiplier;
            if (character.IsClimbing) { return fast ? 62f : 38f; }
            if (character.InWater) { return fast ? 78f : 42f; }
            return fast ? 68f : 22f;
        }

        internal float TargetRate(float load, float adrenaline)
        {
            // HP already includes hypoxia, blood loss and drug effects. Use the strongest
            // explanation for the compensatory rise instead of counting the same injury twice.
            float target = 70f + 42f * injury * injury;
            target = Math.Max(target, 70f + 72f * Fraction(bloodLoss - 8f, 46f));
            target = Math.Max(target, 70f + 52f * Fraction(oxygenLoss - 25f, 75f));
            target = Math.Max(target, 70f + 35f * Fraction(withdrawal - 20f, 60f));

            // Effort and alarm share a limited reserve. Only an explicit rhythm disorder
            // can drive the monitor into the highest range.
            target += load * (180f - target) / 110f;
            target += 16f * adrenaline * Fraction(185f - target, 90f);
            target = Math.Min(176f, target);
            if (tachycardia > 0f) { target = Math.Max(target, 100f + 90f * tachycardia); }

            // Vanilla oxygenlow spans 0..200 (100 means zero oxygen). At deep oxygen
            // debt or a severe overdose, the pulse can slow even with tachycardia present.
            float depression = Math.Max(Fraction(oxygenLoss - 105f, 90f), Fraction(overdose - 35f, 40f));
            target += (46f - target) * depression;
            // Negative HP is survivable. Apply the remaining reserve last so that drugs
            // and explicit tachycardia cannot mask a terminal decline.
            return 32f + (target - 32f) * reserve;
        }
    }
}
