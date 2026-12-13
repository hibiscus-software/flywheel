/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace Flywheel.Effects
{
    // Client-only steam and smoke effects for a traction engine. The engine entity
    // drives the "steam" clip and syncs fire, load and pressure through
    // WatchedAttributes (keys below). Port positions in SteamData use the art
    // kit's native frame: forward -X, axles along Z.
    public sealed class SteamVehicle : EntityBehavior
    {
        public const string FireKey = "flywheelSteamFire";         // 0..1
        public const string LoadKey = "flywheelSteamLoad";         // 0..1
        public const string PressureKey = "flywheelSteamPressure"; // pressure / relief pressure; valves lift at 1.0
        private SteamEmitter emitter;
        private readonly Vec3d origin=new Vec3d();
        private readonly Vec3f velocity=new Vec3f();
        private bool seen;
        private double offset, lift;
        private float elapsed;
        public SteamVehicle(Entity owner) : base(owner) { }
        public override string PropertyName() { return "flywheelsteam"; }
        public override void Initialize(EntityProperties properties, JsonObject attributes)
        {
            base.Initialize(properties, attributes);
            var api=entity.Api as ICoreClientAPI;
            if (api==null) return;
            emitter=new SteamEmitter(api,attributes["size"].AsString("medium"));
            offset=attributes["yawOffsetDegrees"].AsFloat(-90f)*Math.PI/180.0;
            lift=attributes["groundOffset"].AsFloat(0f);
        }
        public override void OnGameTick(float deltaTime)
        {
            if (emitter==null) return;
            elapsed+=deltaTime;
            if (elapsed<.025f) return;
            float dt=elapsed;
            elapsed=0f;
            var p=entity.Pos;
            double dx=p.X-origin.X, dy=p.InternalY+lift-origin.Y, dz=p.Z-origin.Z;
            // Reject discontinuities when the entity first appears or teleports.
            if (seen && dt<.25f && dx*dx+dy*dy+dz*dz<dt*dt*400) {
                velocity.X=(float)(dx/dt);
                velocity.Y=(float)(dy/dt);
                velocity.Z=(float)(dz/dt);
            } else velocity.X=velocity.Y=velocity.Z=0;
            seen=true;
            origin.Set(p.X,p.InternalY+lift,p.Z);
            // The client animator only exists once the shape has been tesselated; before that
            // AnimationManager.GetAnimationState throws.
            var am=entity.AnimManager;
            var state=am==null || am.Animator==null ? null : am.GetAnimationState("steam");
            // 2.1 kit: a clip held at speed 0 is stopped (the engine holds the crank in place
            // rather than stopping the clip, which would snap it back to frame 0).
            bool run=state!=null && state.Active && state.meta!=null && state.meta.AnimationSpeed!=0;
            var a=entity.WatchedAttributes;
            emitter.Tick(dt,origin,p.Yaw+offset,velocity,
                a.GetFloat(FireKey,0f),a.GetFloat(LoadKey,0f),
                a.GetFloat(PressureKey,0f),run,run ? state.CurrentFrame : -1f);
        }
    }
}
