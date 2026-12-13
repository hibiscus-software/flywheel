/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Flywheel.Effects
{
    public sealed class SteamMode
    {
        public readonly string Name;
        public readonly float Fire, Load, Pressure, Steam, Travel;
        public SteamMode(string name, float fire, float load, float pressure, float steam, float travel)
        { Name=name; Fire=fire; Load=load; Pressure=pressure; Steam=steam; Travel=travel; }
    }
    public sealed class SteamPorts
    {
        public readonly string Size;
        public readonly float Scale;
        public readonly Vec3d Stack, DrainNear, DrainFar, ValveNear, ValveFar;
        public SteamPorts(string size, float scale, Vec3d stack, Vec3d dn, Vec3d df, Vec3d vn, Vec3d vf)
        { Size=size; Scale=scale; Stack=stack; DrainNear=dn; DrainFar=df; ValveNear=vn; ValveFar=vf; }
    }
    public sealed class SteamEmitter
    {
        private readonly SteamCycle cycle = new SteamCycle();
        private readonly SteamPorts ports;
        private readonly ICoreClientAPI client;
        private readonly Action<int,int> spawn;
        private readonly Vec3d centre = new Vec3d();
        private float cos, sin, load, vx, vy, vz, distanceScale;
        private bool visible;
        public SteamEmitter(ICoreClientAPI api, string size)
        {
            client = api;
            ports = Array.Find(SteamData.Engines, p => p.Size == size);
            if (ports == null) throw new ArgumentException("Unknown traction engine size", "size");
            spawn = SpawnPair;
        }
        // Position in blocks at ground centre. Yaw is the rotation from native -X,
        // radians about +Y. Supply velocity in world blocks/s, not entity motion units.
        // Pass -1 when no valid animation cursor exists. No timing fallback is invented.
        public void Tick(float dt, Vec3d origin, double yaw, Vec3f velocity, float fire,
                         float workload, float normalizedPressure, bool turning, float steamFrame)
        {
            if (client.World.Player == null || client.World.Player.Entity == null) return;
            var eye=client.World.Player.Entity.Pos;
            double dx=eye.X-origin.X, dy=eye.InternalY-origin.Y, dz=eye.Z-origin.Z;
            double d2=dx*dx+dy*dy+dz*dz;
            visible=d2<72*72;
            distanceScale=d2<32*32 ? 1f : .52f;
            centre.Set(origin.X,origin.Y,origin.Z);
            cos=(float)Math.Cos(yaw); sin=(float)Math.Sin(yaw);
            load=Math.Max(0f,Math.Min(1f,workload));
            vx=velocity.X; vy=velocity.Y; vz=velocity.Z;
            cycle.Tick(dt,fire,load,normalizedPressure,turning,steamFrame,ports.Scale,spawn);
        }
        private void SpawnPair(int kind, int number)
        {
            if (!visible) return;
            if (distanceScale<1) number=(number+1)/2;
            if (kind<=2) Send(kind,number,ports.Stack,0);
            else {
                Send(kind,number,kind==3?ports.DrainNear:ports.ValveNear,1);
                Send(kind,number,kind==3?ports.DrainFar:ports.ValveFar,-1);
            }
        }
        private void Send(int kind, int count, Vec3d point, int side)
        {
            float s=ports.Scale;
            bool dark=kind<2;
            // Types 0 coal, 1 residual, 2 exhaust beat, 3 drains, 4 relief.
            float radius=.034f*s, ySpeed=1.3f, spread=.23f, sideSpeed=0f;
            float life=1f, size=1f, growth=3f, wind=.7f, inherit=.20f;
            int a=155,r=235,g=242,b=244;
            switch (kind) {
                case 0:
                    a=108+(int)(69*load); r=53-(int)(25*load); g=r; b=r+3;
                    ySpeed=1.13f+.89f*load; life=2.24f; size=1.6f+load; growth=5.1f;
                    wind=.94f; spread=.21f+.14f*load; break;
                case 1:
                    a=91; r=94; g=93; b=92; life=1.91f; size=1.25f; growth=3.4f;
                    ySpeed=.72f; wind=.84f; spread=.14f; break;
                case 2:
                    ySpeed=2.12f+load; life=.74f; size=1.09f+.42f*load; growth=3.9f;
                    spread=.32f; wind=.56f; inherit=.38f; break;
                case 3:
                    radius=.011f*s; ySpeed=.21f; sideSpeed=side*2.18f; life=.59f;
                    size=.78f; growth=3.05f; wind=.24f; inherit=.64f; spread=.29f; break;
                case 4:
                    radius=.009f*s; ySpeed=2.31f; sideSpeed=.72f*side; life=.63f;
                    a=183; size=.62f; growth=2.58f; wind=.33f; inherit=.43f; spread=.17f; break;
            }
            double x=centre.X+cos*point.X+sin*point.Z;
            double y=centre.Y+point.Y+(kind==3 ? 0 : .014*s);
            double z=centre.Z-sin*point.X+cos*point.Z;
            float ux=sin*sideSpeed*s+vx*inherit;
            float uy=ySpeed*(.65f+.35f*s)+vy*inherit;
            float uz=cos*sideSpeed*s+vz*inherit;
            var p=new SimpleParticleProperties(count,count,ColorUtil.ToRgba(a,r,g,b),
                new Vec3d(x-radius,y,z-radius),new Vec3d(x+radius,y+.012*s,z+radius),
                new Vec3f(ux-spread,uy-.14f,uz-spread),new Vec3f(ux+spread,uy+.19f,uz+spread),
                life, dark ? -.011f : -.025f, size*s*.76f, size*s*1.24f, EnumParticleModel.Quad);
            p.WithTerrainCollision=false;
            p.WindAffectednes=wind;
            p.OpacityEvolve=EvolvingNatFloat.create(EnumTransformFunction.LINEAR,-a);
            p.SizeEvolve=EvolvingNatFloat.create(EnumTransformFunction.LINEAR,growth*s);
            client.World.SpawnParticles(p);
        }
    }
}
