using System;
using System.Collections.Generic;

namespace PulseHealthBar
{
    internal sealed class PulseRhythm
    {
        internal const double Window = 2.4;
        internal const float PeakPhase = 0.32f;
        internal const float LowHealth = 0.30f;

        internal readonly record struct Beat(double Start, double Duration)
        {
            public double End => Start + Duration;
            // A slower rhythm lengthens the pause more than the electrical complex.
            public double WaveDuration => Math.Min(Duration * 1.18, Math.Min(0.82, Duration * 0.55 + 0.30));
            public double At(float phase) => Math.Min(End, Start + phase * WaveDuration);
        }

        internal readonly Queue<Beat> Beats = new(10);
        internal double Time { get; private set; }
        internal int Bpm => Beats.Count == 0 ? 0 : (int)Math.Round(60.0 / current.Duration);
        private Beat current;
        private float rate;
        private float recovery;
        private double shotUntil, turretUntil, swingUntil, hitUntil, hurtUntil;
        private float alarm, sustainedStress, exertion, adrenalineDepot, adrenalineEffect;
        private bool wasCritical;
        internal bool Fibrillating { get; private set; }
        internal bool Arrest { get; private set; }

        internal static float CriticalReserve(float vitality, float minimum) =>
            minimum < 0f ? Math.Clamp(1f - vitality / minimum, 0f, 1f) : 0f;

        private void ClearStress()
        {
            shotUntil = turretUntil = swingUntil = hitUntil = hurtUntil = 0;
            alarm = sustainedStress = exertion = 0f;
        }

        internal void Reset()
        {
            Time = 0;
            Beats.Clear();
            ClearStress();
            rate = recovery = adrenalineDepot = adrenalineEffect = 0f;
            wasCritical = Fibrillating = Arrest = false;
        }

        // Refresh each stimulus independently. Pellets in one shot don't stack,
        // and firing a turret can't prolong the response to an earlier wound.
        internal void NoteShot(bool turret)
        {
            if (turret) { turretUntil = Time + 2.5; }
            else { shotUntil = Time + 2.5; }
        }

        internal void NoteSwing() => swingUntil = Time + 2.5;

        internal void NoteHit(bool incoming, float damageFraction)
        {
            if (!incoming) { hitUntil = Time + 3.5; return; }
            double duration = 3.0 + 4.0 * Math.Clamp(damageFraction / 0.3f, 0f, 1f);
            hurtUntil = Math.Max(hurtUntil, Time + duration);
        }

        private static float Approach(float value, float target, float dt, float seconds) =>
            value + (target - value) * (1f - MathF.Exp(-dt / seconds));

        private float ActivityLoad(float dt, float movement)
        {
            // Additional BPM at sustained effort. A brief shot only reaches a fraction
            // of this demand. The strongest active stimulus wins, independent of fire rate.
            float demand = Time < hurtUntil ? 84f : Time < swingUntil ? 74f :
                Time < hitUntil ? 64f : Time < shotUntil ? 57f : Time < turretUntil ? 40f : 0f;
            // A short alarm subsides quickly. Prolonged combat builds a slower
            // component which persists after the initial drop in pulse.
            alarm = Approach(alarm, demand, dt, demand > alarm ? 6f : 9f);
            sustainedStress = Approach(sustainedStress, demand, dt, demand > sustainedStress ? 22f : 52f);
            float combat = 0.55f * alarm + 0.45f * sustainedStress;
            exertion = Approach(exertion, movement, dt, movement > exertion ? 17f : 32f);
            return Math.Max(combat, exertion) + 0.45f * Math.Min(combat, exertion);
        }

        private float AdrenalineResponse(float dt, float strength)
        {
            // The game's 8 s buff identifies the recipient, not the duration of a heartbeat
            // response. Model gradual uptake and a longer tail without stacking refreshes.
            adrenalineDepot = Math.Max(strength, adrenalineDepot * MathF.Exp(-dt / 150f));
            adrenalineEffect = Approach(adrenalineEffect, adrenalineDepot, dt, 32f);
            return adrenalineEffect;
        }

        // Vary the interval only when a beat starts, so its ECG peak and tone stay in sync.
        private double BeatDuration(double start)
        {
            double intensity = Math.Clamp((rate - 70.0) / 70.0, 0.0, 1.0);
            double amplitude = 0.05 - 0.033 * intensity;
            double breathing = Math.Sin(start * 1.45 + 0.45 * Math.Sin(start * 0.37));
            double drift = Math.Sin(start * 0.53);
            double variation = amplitude * (0.75 * breathing + 0.25 * drift);
            return 60.0 / Math.Min(190.0, rate * (1.0 + variation));
        }

        // True only on the update crossing the same R peak that PulseDisplay draws.
        internal bool Advance(float deltaTime, in PulseState state)
        {
            float dt = Math.Clamp(deltaTime, 0f, 0.25f);
            float adrenaline = AdrenalineResponse(dt, state.Adrenaline);
            if (state.Arrest || state.Fibrillation)
            {
                ClearStress();
                Beats.Clear();
                Time += dt;
                Arrest = state.Arrest;
                Fibrillating = !Arrest && state.Fibrillation;
                rate = 0f;
                return false;
            }
            if (state.Critical) { ClearStress(); }
            float load = state.Critical ? 0f : ActivityLoad(dt, state.Exertion);
            float target = state.TargetRate(load, adrenaline);
            bool restarted = Arrest || Fibrillating;
            if (restarted || (wasCritical && !state.Critical)) { recovery = 15f; }
            wasCritical = state.Critical;
            Arrest = Fibrillating = false;
            if (restarted) { rate = Math.Min(55f, target); }
            if (rate == 0f) { rate = target; }
            // HP and affliction strengths can change in one tick. Bound the slope as
            // well as smoothing it, including after a transfusion or a rhythm restart.
            float response = recovery > 0f ? 6f : target < rate && !state.Critical ? 4f : 1.6f;
            float rise = recovery > 0f ? 4f : 7f;
            float fall = state.Critical ? 10f : 5f;
            recovery = Math.Max(0f, recovery - dt);
            rate += Math.Clamp(Approach(rate, target, dt, response) - rate, -fall * dt, rise * dt);
            if (Beats.Count == 0)
            {
                // Give a newly controlled character a complete, steady trace on the first frame.
                double duration = BeatDuration(Time);
                for (int i = restarted ? 0 : (int)Math.Ceiling(Window / duration); i >= 0; i--)
                {
                    current = new Beat(Time - i * duration, duration);
                    Beats.Enqueue(current);
                }
            }

            bool crossedPeak = false;
            double end = Time + dt;
            while (Time < end)
            {
                if (Time >= current.End)
                {
                    current = new Beat(current.End, BeatDuration(current.End));
                    Beats.Enqueue(current);
                }
                double until = Math.Min(end, current.End);
                double peak = current.At(PeakPhase);
                if (Time < peak && peak <= until) { crossedPeak = true; }
                Time = until;
            }
            while (Beats.Peek().End < Time - Window) { Beats.Dequeue(); }
            return crossedPeak;
        }
    }
}
