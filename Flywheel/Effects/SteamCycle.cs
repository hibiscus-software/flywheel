/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;

namespace Flywheel.Effects
{
    // One instance per machine and per client. No simulated boiler state lives here.
    // The game or host supplies normalized inputs and the actual 64-frame clip cursor.
    public sealed class SteamCycle
    {
        public bool ReliefOpen { get; private set; }
        public bool Turning { get; private set; }
        public float RemainingDrain { get; private set; }
        private float previous = -1, coalCredit, idleCredit, drainCredit, ventCredit;
        private float plume, beatTime, residual;
        private bool lit;
        private static float Min(float a, float b) { return a < b ? a : b; }
        private static float Clamp(float a) { return a < 0 ? 0 : (a > 1 ? 1 : a); }
        public void Tick(float dt, float fire, float load, float pressure, bool run, float frame,
                         float scale, Action<int,int> emit)
        {
            // BEGIN_SHARED
            if (dt <= 0) return;
            dt = Min(dt, .15f);
            fire = Clamp(fire);
            load = Clamp(load);
            bool started = run && !Turning;
            bool stopped = !run && Turning;
            if (started || stopped) {
                RemainingDrain = started ? SteamData.StartSecs : SteamData.StopSecs;
                drainCredit = 1;
                previous = -1;
            }
            Turning = run;
            if (pressure >= SteamData.OpenAt) ReliefOpen = true;
            if (pressure <= SteamData.CloseAt) ReliefOpen = false;
            if (lit && fire <= 0) residual = 1.8f;
            lit = fire > 0;
            if (lit) residual = 0;
            if (run && frame >= 0) {
                // Wrap-aware boundary crossing, including reverse playback.
                // A seek or a long gap cannot release a backlog of particles.
                if (previous >= 0) {
                    float delta = frame - previous;
                    if (delta < -32) delta += SteamData.CycleFrames;
                    if (delta > 32) delta -= SteamData.CycleFrames;
                    float f = previous % SteamData.BeatFrames;
                    if (delta > -12 && delta < 12 &&
                        (f + delta >= SteamData.BeatFrames || f + delta < 0)) {
                        beatTime = .116f;
                        plume = 2;
                    }
                }
                previous = frame;
            } else {
                previous = -1;
                beatTime = 0;
                plume = 0;
            }
            // Budget is in particle counts, independent of frame rate.
            if (lit && run) {
                coalCredit += dt * scale * fire * (15 + 26 * load);
                idleCredit = 0;
            } else {
                coalCredit = 0;
                if (lit || residual > 0) {
                    idleCredit += dt * scale * (lit ? 4 + fire * 11 : 4 * residual / 1.8f);
                } else idleCredit = 0;
            }
            if (residual > 0) residual -= dt;
            if (beatTime > 0) {
                plume += Min(dt, beatTime) * scale * (43 + 41 * load);
                beatTime -= dt;
            }
            if (RemainingDrain > 0) {
                drainCredit += Min(dt, RemainingDrain) * scale * (16 + 24 * Clamp(RemainingDrain));
                RemainingDrain -= dt;
                if (RemainingDrain < 0) RemainingDrain = 0;
            }
            if (ReliefOpen) ventCredit += dt * scale * (21 + 34 * Clamp((pressure - 1) * 3));
            else ventCredit = 0;
            if (coalCredit >= 1) { emit(0, (int)coalCredit); coalCredit %= 1; }
            if (idleCredit >= 1) { emit(1, (int)idleCredit); idleCredit %= 1; }
            if (plume >= 1) { emit(2, (int)plume); plume %= 1; }
            if (drainCredit >= 1) { emit(3, (int)drainCredit); drainCredit %= 1; }
            if (ventCredit >= 1) { emit(4, (int)ventCredit); ventCredit %= 1; }
            // END_SHARED
        }
    }
}
