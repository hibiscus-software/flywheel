/*
 * Copyright (C), 2026 Hibiscus Software. Some rights reserved. This work is
 * licensed under the terms of the MIT license which can be found in the
 * root directory of this project.
 */

using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;

namespace Flywheel.Engine;

/// <summary>
/// Turns the loaded engine shape into the one we animate and render.
///
/// The V2 art faces -X, but everything in Flywheel (movement, seats, collision) treats the
/// model's +X as the front. Rather than patch every consumer of entity yaw, the whole model is
/// parented to one invisible pivot element turned by <see cref="EngineConfig.ModelYawOffsetDeg"/>
/// about the block centre. The renderer, the animator, attachment points and the vanilla seat
/// code then all see a +X-forward model. The JSON <c>shape.rotateY</c> can't do this: the 1.22
/// renderer applies it twice (tesselation and model matrix), and seats ignore it.
///
/// We also append the code-built steering animation here. The result is cached per source shape
/// (one per size); it's a deep clone, so the asset's shape is never modified.
/// </summary>
public static class EngineShape
{
    public const string PivotName = "flywheel-yaw-pivot";
    /// <summary>Steering clip: frame 0 = full left lock, <see cref="SteerFrames"/> = full right.</summary>
    public const string SteerAnim = "fw-steer";
    public const int SteerFrames = 20;
    /// <summary>Animation version for every engine clip: 0 rotates about rotationOrigin.</summary>
    public const int AnimVersion = 0;

    private static readonly ConditionalWeakTable<Shape, Shape> Cache = new();

    public static Shape Prepare(Shape source, EngineConfig cfg, ILogger logger, string shapePathForLogging)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(source, out Shape cached)) return cached;
        }

        Shape shape = source.Clone();
        AddYawPivot(shape, cfg.ModelYawOffsetDeg);

        // Spin animated parts about their rotationOrigin. In animation version 1 the game applies
        // a keyframe rotation about the element's `from` corner instead, so every wheel, the
        // crankshaft, countershaft, governor and connecting rod orbited a corner: wheels bobbed
        // into the ground and the linkage swung about. The art (and its preview) puts each pivot
        // at rotationOrigin, which is what version 0 uses. For anything not animated the two
        // versions build the same matrix, so the static model, pivot and attachment points are
        // unchanged. Clone() deep-copies the clips, so the asset itself is untouched.
        foreach (Animation anim in shape.Animations ?? System.Array.Empty<Animation>())
        {
            anim.Version = AnimVersion;
        }

        ShapeElement steer = shape.GetElementByName(cfg.Parts.Steer);
        if (steer != null)
        {
            var anims = new List<Animation>(shape.Animations ?? System.Array.Empty<Animation>());
            anims.Add(SteerAnimation(steer.Name, cfg.SteerVisualDeg, AnimVersion));
            shape.Animations = anims.ToArray();
        }
        else
        {
            logger.Warning("[Flywheel] Shape {0} has no steering element '{1}'; the front wheels won't turn.",
                shapePathForLogging, cfg.Parts.Steer);
        }

        lock (Cache)
        {
            if (Cache.TryGetValue(source, out Shape other)) return other;
            Cache.Add(source, shape);
        }
        return shape;
    }

    /// <summary>Parent every element of <paramref name="shape"/> (already a clone) to one
    /// invisible pivot turned <paramref name="deg"/> about the block centre. Also used for the
    /// plows, whose art faces -X like the engines'.</summary>
    public static void AddYawPivot(Shape shape, float deg)
    {
        if (deg == 0f) return;
        var pivot = new ShapeElement
        {
            Name = PivotName,
            From = new double[] { 0, 0, 0 },
            To = new double[] { 0, 0, 0 },
            RotationOrigin = new double[] { 8, 0, 8 },  // block centre, in shape units
            RotationY = deg,
            FacesResolved = new ShapeElementFace[6],     // no faces: nothing to tesselate
            Children = shape.Elements,
        };
        pivot.ResolveReferences();
        shape.Elements = new[] { pivot };

        // Clone() copies each element's cached inverse bind matrix, and the source shape's
        // were computed without the pivot. The animator multiplies every animated joint by
        // that inverse, so stale ones apply the pivot turn twice and fling moving parts
        // (wheels, crank, steering) to mirrored spots. Clear them; InitForAnimations rebuilds
        // them from the new parent chain.
        ClearInverseTransforms(shape.Elements);
    }

    private static void ClearInverseTransforms(ShapeElement[] elements)
    {
        if (elements == null) return;
        foreach (ShapeElement e in elements)
        {
            e.inverseModelTransform = null;
            ClearInverseTransforms(e.Children);
        }
    }

    /// <summary>A pose clip for the steering element: we place its frame directly, never play it.
    /// Turning about +Y swings the front to the model's left whichever way the art faces.
    /// Every rotation axis is set: the keyframe lerp reads all three. The version must match the
    /// other clips (<see cref="AnimVersion"/>): the animator uses the highest running one for all.</summary>
    private static Animation SteerAnimation(string element, float lockDeg, int version)
    {
        AnimationKeyFrame Pose(int frame, double yDeg) => new AnimationKeyFrame
        {
            Frame = frame,
            Elements = new Dictionary<string, AnimationKeyFrameElement>
            {
                [element] = new AnimationKeyFrameElement { RotationX = 0.0, RotationY = yDeg, RotationZ = 0.0 },
            },
        };

        return new Animation
        {
            Code = SteerAnim,
            Name = SteerAnim,
            Version = version,
            QuantityFrames = SteerFrames + 1,
            KeyFrames = new[] { Pose(0, lockDeg), Pose(SteerFrames, -lockDeg) },
            OnAnimationEnd = EnumEntityAnimationEndHandling.Hold,
            OnActivityStopped = EnumEntityActivityStoppedHandling.Stop,
        };
    }
}
