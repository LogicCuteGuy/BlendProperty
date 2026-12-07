#if BLEND_UDON
using UdonSharpEditor;
#else
using UdonSharpUndo = BlendProperty.Standalone.Editor.NativeUndo;
#endif
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using PSCurveMode = UnityEngine.ParticleSystemCurveMode;

namespace BlendProperty.Udon.Editor
{
    /// <summary>
    /// Converts Unity Particle Systems to Blend Udon Particles: right-click a Particle System component, GameObjects in
    /// the Hierarchy (every Particle System under them), or prefab assets in the Project. Each one gets a child
    /// "<name> Blend" turned to Unity's shape direction (+Z there, +Y here), is baked, and the Unity Particle
    /// System is removed. Undo puts it back. What has no equal here (sub emitters, trails, lights, external forces,
    /// plane collisions) is listed in the Console.
    /// </summary>
    static class ParticleSystemConverter
    {
        const string Menu = "Convert to Blend Property Particles";

        [MenuItem("CONTEXT/ParticleSystem/" + Menu)]
        static void FromComponent(MenuCommand c) => Convert((ParticleSystem)c.context);

        [MenuItem("GameObject/Blend Property/" + Menu, false, 11)]
        [MenuItem("Assets/Blend Property/" + Menu)]
        static void FromSelection()
        {
            int n = 0;
            foreach (var go in Selection.gameObjects)
            {
                if (!EditorUtility.IsPersistent(go)) continue;
                string path = AssetDatabase.GetAssetPath(go);
                if (!path.EndsWith(".prefab")) continue;
                var root = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    var all = root.GetComponentsInChildren<ParticleSystem>(true);
                    foreach (var ps in all) if (Convert(ps)) n++;
                    if (all.Length > 0) PrefabUtility.SaveAsPrefabAsset(root, path);
                }
                finally { PrefabUtility.UnloadPrefabContents(root); }
            }
            // scene objects: a parent and its child both selected must not convert twice
            foreach (var ps in Selection.gameObjects.Where(g => !EditorUtility.IsPersistent(g))
                         .SelectMany(g => g.GetComponentsInChildren<ParticleSystem>(true)).Distinct().ToArray())
                if (Convert(ps)) n++;
            Debug.Log($"[BlendUdonParticles] Converted {n} Particle System(s).");
        }

        [MenuItem("GameObject/Blend Property/" + Menu, true)]
        [MenuItem("Assets/Blend Property/" + Menu, true)]
        static bool CanConvert() => Selection.gameObjects.Any(g => g.GetComponentInChildren<ParticleSystem>(true));

        /// <summary>Replaces ps with a baked Blend Udon Particles. False (and ps kept) when the bake fails.</summary>
        public static bool Convert(ParticleSystem ps)
        {
            var psr = ps.GetComponent<ParticleSystemRenderer>();
            var main = ps.main;
            var sh = ps.shape;
            var dropped = new List<string>();
            Undo.SetCurrentGroupName(Menu);
            int group = Undo.GetCurrentGroup();

            var go = new GameObject(ps.name + " Blend") { layer = ps.gameObject.layer }; // the name also names the baked assets
            go.transform.SetParent(ps.transform, false);
            bool meshShape = sh.enabled && (sh.shapeType == ParticleSystemShapeType.Mesh || sh.shapeType == ParticleSystemShapeType.MeshRenderer
                                            || sh.shapeType == ParticleSystemShapeType.SkinnedMeshRenderer);
            if (sh.enabled)
            {
                go.transform.localPosition = sh.position;
                go.transform.localRotation = Quaternion.Euler(sh.rotation) * (meshShape ? Quaternion.identity : Quaternion.Euler(90f, 0f, 0f));
            }
            else go.transform.localRotation = Quaternion.Euler(90f, 0f, 0f); // Unity's no-shape emits along +Z
            Undo.RegisterCreatedObjectUndo(go, Menu);

            var p = (BlendUdonParticles)UdonSharpUndo.AddComponent(go, typeof(BlendUdonParticles));

            // Main
            p.emitting = main.playOnAwake;
            p.duration = Mathf.Max(0.05f, main.duration);
            p.looping = main.loop;
            Range(main.startLifetime, out p.lifetime, out p.lifetimeRandom);
            p.lifetime = Mathf.Max(0.01f, p.lifetime);
            Range(main.startSpeed, out p.normal, out p.speedRandom);
            Range(main.startSize, out p.size, out p.sizeRandom);
            StartColors(main.startColor, out p.startColor, out p.startColor2);
            // Random Color picks any point of the gradient: keep all of it, not only its two ends
            p.useStartColorGradient = main.startColor.mode == ParticleSystemGradientMode.RandomColor && main.startColor.gradient != null;
            if (p.useStartColorGradient) p.startColorGradient = main.startColor.gradient;
            Spread(main.startRotation, out p.startRotation, out p.startRotationRandom);
            p.simulationSpace = main.simulationSpace == ParticleSystemSimulationSpace.Local ? BlendUdonSimulationSpace.Local : BlendUdonSimulationSpace.World;
            p.gravity = Physics.gravity * main.gravityModifier.Evaluate(0f, 1f);
            p.number = Mathf.Max(1, main.maxParticles);

            // Emission
            var em = ps.emission;
            p.autoRate = false;
            p.rate = em.enabled ? em.rateOverTime.Evaluate(0f, 1f) : 0f;
            p.rateOverDistance = em.enabled ? em.rateOverDistance.Evaluate(0f, 1f) : 0f;
            var bursts = new ParticleSystem.Burst[em.enabled ? em.burstCount : 0];
            em.GetBursts(bursts);
            p.bursts = bursts.Select(b => new Vector4(b.time, b.count.Evaluate(0f, 1f), b.cycleCount, b.repeatInterval)).ToArray();

            // Shape
            p.shapeRadius = sh.radius;
            p.radiusThickness = sh.radiusThickness;
            p.coneAngle = Mathf.Clamp(sh.angle, 0f, 90f);
            if (!sh.enabled) { p.shape = BlendUdonParticleShape.Cone; p.shapeRadius = 0f; p.coneAngle = 0f; }
            else switch (sh.shapeType)
            {
                case ParticleSystemShapeType.Sphere: case ParticleSystemShapeType.SphereShell: p.shape = BlendUdonParticleShape.Sphere; break;
                case ParticleSystemShapeType.Hemisphere: case ParticleSystemShapeType.HemisphereShell: p.shape = BlendUdonParticleShape.Hemisphere; break;
                case ParticleSystemShapeType.Cone: case ParticleSystemShapeType.ConeShell:
                case ParticleSystemShapeType.ConeVolume: case ParticleSystemShapeType.ConeVolumeShell: p.shape = BlendUdonParticleShape.Cone; break;
                case ParticleSystemShapeType.Circle: case ParticleSystemShapeType.CircleEdge: case ParticleSystemShapeType.Donut:
                    p.shape = BlendUdonParticleShape.Circle; break;
                case ParticleSystemShapeType.SingleSidedEdge: p.shape = BlendUdonParticleShape.Edge; break;
                case ParticleSystemShapeType.Rectangle:
                case ParticleSystemShapeType.Box: case ParticleSystemShapeType.BoxShell: case ParticleSystemShapeType.BoxEdge:
                    p.shape = BlendUdonParticleShape.Box;
                    // Unity's box is in its +Z-forward frame; the child turned +Z to +Y, so Unity Y is our Z
                    p.boxSize = sh.shapeType == ParticleSystemShapeType.Rectangle
                        ? new Vector3(sh.scale.x, 0f, sh.scale.y) : new Vector3(sh.scale.x, sh.scale.z, sh.scale.y);
                    break;
                default: // Mesh, MeshRenderer, SkinnedMeshRenderer, Sprite, SpriteRenderer
                    Mesh m = sh.shapeType == ParticleSystemShapeType.Mesh ? sh.mesh
                        : sh.meshRenderer && sh.meshRenderer.TryGetComponent(out MeshFilter mf) ? mf.sharedMesh
                        : sh.skinnedMeshRenderer ? sh.skinnedMeshRenderer.sharedMesh : null;
                    if (m) { p.shape = BlendUdonParticleShape.Mesh; Undo.AddComponent<MeshFilter>(go).sharedMesh = m; }
                    else { p.shape = BlendUdonParticleShape.Sphere; dropped.Add($"shape {sh.shapeType} (Sphere used)"); }
                    p.emitFrom = sh.meshShapeType == ParticleSystemMeshShapeType.Vertex ? BlendUdonEmitFrom.Verts : BlendUdonEmitFrom.Faces;
                    break;
            }
            // ponytail: shape Scale only kept for Box; other shapes use Radius alone

            // Velocity
            var iv = ps.inheritVelocity;
            if (iv.enabled) p.objectVelocity = iv.curve.Evaluate(0f, 1f);
            var vol = ps.velocityOverLifetime;
            if (vol.enabled)
            {
                var v = new Vector3(vol.x.Evaluate(0f, 1f), vol.y.Evaluate(0f, 1f), vol.z.Evaluate(0f, 1f));
                // ponytail: Local space turned to world once, at convert time; follows the emitter's turn no more
                p.velocityOverLifetime = vol.space == ParticleSystemSimulationSpace.Local ? ps.transform.TransformDirection(v) : v;
            }
            var lv = ps.limitVelocityOverLifetime;
            if (lv.enabled)
            {
                p.maxSpeed = lv.limit.Evaluate(0f, 1f);
                p.damping = Mathf.Clamp01(lv.drag.Evaluate(0f, 1f) / 30f); // drag per second → per 1/30 s
            }

            // Forces
            var noise = ps.noise;
            if (noise.enabled)
            {
                p.noiseStrength = noise.strength.Evaluate(0f, 1f);
                p.noiseFrequency = noise.frequency;
                p.noiseScrollSpeed = noise.scrollSpeed.Evaluate(0f, 1f);
            }

            // Over Lifetime
            var col = ps.colorOverLifetime;
            p.useColorOverLifetime = col.enabled;
            if (col.enabled) p.colorOverLifetime = col.color.mode == ParticleSystemGradientMode.TwoGradients ? col.color.gradientMax
                : col.color.mode == ParticleSystemGradientMode.Gradient ? col.color.gradient : Flat(col.color.Evaluate(0f, 1f));
            var sol = ps.sizeOverLifetime;
            p.useSizeOverLifetime = sol.enabled;
            if (sol.enabled) p.sizeOverLifetime = Sample(sol.size);
            var rol = ps.rotationOverLifetime;
            if (rol.enabled) Spread(rol.z, out p.rotationSpeed, out p.rotationSpeedRandom);

            // Texture Sheet Animation
            var tsa = ps.textureSheetAnimation;
            if (tsa.enabled && tsa.mode == ParticleSystemAnimationMode.Grid)
            {
                p.tilesX = Mathf.Max(1, tsa.numTilesX);
                p.tilesY = tsa.animation == ParticleSystemAnimationType.SingleRow ? 1 : Mathf.Max(1, tsa.numTilesY);
                p.sheetCycles = tsa.cycleCount;
                p.randomStartFrame = tsa.startFrame.mode == PSCurveMode.TwoConstants || tsa.startFrame.mode == PSCurveMode.TwoCurves;
            }

            // Collision: World mode → the nearest Sphere / Capsule / Box colliders on its layers, in this scene (8 each)
            var cm = ps.collision;
            if (cm.enabled && cm.type == ParticleSystemCollisionType.World)
            {
                int mask = cm.collidesWith;
                Vector3 at = ps.transform.position;
                var cols = ps.gameObject.scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<Collider>(true))
                    .Where(c => !c.isTrigger && (mask & (1 << c.gameObject.layer)) != 0)
                    .OrderBy(c => (c.bounds.center - at).sqrMagnitude).ToArray();
                p.sphereColliders = cols.OfType<SphereCollider>().Take(8).ToArray();
                p.capsuleColliders = cols.OfType<CapsuleCollider>().Take(8).ToArray();
                p.boxColliders = cols.OfType<BoxCollider>().Take(8).ToArray();
                p.collisionLayers = mask;
            }
            else if (cm.enabled) dropped.Add("plane collision");

            // Renderer
            Material src = psr ? psr.sharedMaterial : null;
            if (psr)
            {
                switch (psr.renderMode)
                {
                    case ParticleSystemRenderMode.Stretch:
                        p.renderMode = BlendUdonBillboard.Stretched; p.lengthScale = psr.lengthScale; p.speedScale = psr.velocityScale; break;
                    case ParticleSystemRenderMode.HorizontalBillboard: p.renderMode = BlendUdonBillboard.Horizontal; break;
                    case ParticleSystemRenderMode.VerticalBillboard: p.renderMode = BlendUdonBillboard.Vertical; break;
                    case ParticleSystemRenderMode.Mesh:
                        if (psr.mesh) { p.renderAs = BlendUdonRenderAs.Object; p.instanceMesh = psr.mesh; }
                        break;
                    case ParticleSystemRenderMode.None: dropped.Add("renderer None (Billboard used)"); break;
                }
            }
            // our own renderer up front so the bake keeps its material: Halo gets a look copied from the Unity one,
            // Object hands the Unity material to the bake, which carries its look over to the instance shader
            // built fully, then registered: redo rebuilds what was there at registration
            var rgo = new GameObject("Particles", typeof(MeshFilter), typeof(MeshRenderer)) { layer = go.layer };
            rgo.transform.SetParent(go.transform, false);
            var mr = rgo.GetComponent<MeshRenderer>();
            mr.sharedMaterial = p.renderAs == BlendUdonRenderAs.Object ? src : HaloLook(src, ps.name);
            Undo.RegisterCreatedObjectUndo(rgo, Menu);
            Undo.RecordObject(p, Menu);
            p.particleRenderer = mr;

            if (ps.subEmitters.enabled) dropped.Add("sub emitters");
            if (ps.trails.enabled) dropped.Add("trails");
            if (ps.lights.enabled) dropped.Add("lights");
            if (ps.externalForces.enabled) dropped.Add("external forces (add Blend Force Fields)");
            if (ps.trigger.enabled) dropped.Add("triggers");
            if (ps.customData.enabled) dropped.Add("custom data");

            BlendUdonParticlesEditor.Bake(p);
            if (!p.state)
            {
                Debug.LogError($"[BlendUdonParticles] {ps.name}: bake failed (see above), Unity Particle System kept.", ps);
                Undo.DestroyObjectImmediate(go);
                return false;
            }
            Undo.DestroyObjectImmediate(ps);
            if (psr) Undo.DestroyObjectImmediate(psr);
            Undo.CollapseUndoOperations(group); // one Ctrl+Z per conversion
            if (dropped.Count > 0) Debug.LogWarning($"[BlendUdonParticles] {go.transform.parent.name}: not converted: {string.Join(", ", dropped)}.", go);
            return true;
        }

        // value at max, and the share by which it can be smaller (the "Random" sliders)
        static void Range(ParticleSystem.MinMaxCurve c, out float value, out float random)
        {
            float hi = c.Evaluate(0f, 1f), lo = c.Evaluate(0f, 0f);
            value = Mathf.Max(hi, lo);
            random = value > 0f ? Mathf.Clamp01(1f - Mathf.Min(hi, lo) / value) : 0f;
        }

        // radians min..max → degrees middle ± half
        static void Spread(ParticleSystem.MinMaxCurve c, out float mid, out float half)
        {
            float hi = c.Evaluate(0f, 1f) * Mathf.Rad2Deg, lo = c.Evaluate(0f, 0f) * Mathf.Rad2Deg;
            mid = (hi + lo) * 0.5f;
            half = Mathf.Abs(hi - lo) * 0.5f;
        }

        static void StartColors(ParticleSystem.MinMaxGradient g, out Color a, out Color b)
        {
            switch (g.mode)
            {
                case ParticleSystemGradientMode.TwoColors: a = g.colorMin; b = g.colorMax; break;
                case ParticleSystemGradientMode.Gradient: case ParticleSystemGradientMode.RandomColor:
                    a = g.gradient.Evaluate(0f); b = g.gradient.Evaluate(1f); break;
                case ParticleSystemGradientMode.TwoGradients: a = g.gradientMin.Evaluate(0f); b = g.gradientMax.Evaluate(0f); break;
                default: a = b = g.color; break;
            }
        }

        static Gradient Flat(Color c)
        {
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(c, 0f), new GradientColorKey(c, 1f) }, new[] { new GradientAlphaKey(c.a, 0f), new GradientAlphaKey(c.a, 1f) });
            return g;
        }

        // 8 keys, what the shader keeps of a size curve anyway; covers constant, curve and two-curve modes alike
        static AnimationCurve Sample(ParticleSystem.MinMaxCurve c)
        {
            var keys = new Keyframe[8];
            for (int i = 0; i < 8; i++) { float t = i / 7f; keys[i] = new Keyframe(t, c.Evaluate(t, 1f)); }
            var curve = new AnimationCurve(keys);
            for (int i = 0; i < 8; i++) curve.SmoothTangents(i, 0f);
            return curve;
        }

        // a Blend Property/Particles material asset with the Unity material's texture, tint and blending
        static Material HaloLook(Material src, string name)
        {
            var m = new Material(Shader.Find("Blend Property/Particles")) { name = name + " Particles" };
            Color tint = Color.white;
            Texture tex = null;
            if (src)
            {
                tex = src.HasProperty("_MainTex") ? src.GetTexture("_MainTex") : src.HasProperty("_BaseMap") ? src.GetTexture("_BaseMap") : null;
                tint = src.HasProperty("_TintColor") ? src.GetColor("_TintColor") * 2f // legacy particle shaders tint at 0.5 = white
                    : src.HasProperty("_Color") ? src.GetColor("_Color") : src.HasProperty("_BaseColor") ? src.GetColor("_BaseColor") : Color.white;
                bool add = src.shader.name.Contains("Add") || (src.HasProperty("_Mode") && Mathf.Approximately(src.GetFloat("_Mode"), 4f));
                m.SetFloat("_Additive", add ? 1f : 0f);
            }
            m.SetTexture("_MainTex", tex);
            m.SetColor("_Color", tint);
            m.SetColor("_EndColor", tint); // Unity keeps its colour without Color over Lifetime
            m.SetFloat("_Round", tex ? 0f : 1f); // the texture has its own shape
            const string folder = "Assets/BlendProperty/Baked";
            if (!AssetDatabase.IsValidFolder("Assets/BlendProperty")) AssetDatabase.CreateFolder("Assets", "BlendProperty");
            if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder("Assets/BlendProperty", "Baked");
            AssetDatabase.CreateAsset(m, AssetDatabase.GenerateUniqueAssetPath($"{folder}/{name}_look.mat"));
            return m;
        }
    }
}
