#if BLEND_UDON
using UdonSharp;
using UdonSharpEditor;
#else
using BlendProperty.Standalone;
using UdonSharpBehaviour = BlendProperty.Standalone.BlendBehaviour;
using UdonSharpUndo = BlendProperty.Standalone.Editor.NativeUndo;
using UdonSharpEditorUtility = BlendProperty.Standalone.Editor.NativeEditorUtility;
using UdonSharpGUI = BlendProperty.Standalone.Editor.NativeGUI;
#endif
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace BlendProperty.Udon.Editor
{
    /// <summary>
    /// Blend Udon Particles inspector: Preview plays the particles in the Scene view without entering Play mode (like
    /// Unity's Particle Effect panel), Bursts show as a table, and changing a baked setting rebakes by itself.
    /// </summary>
    [CustomEditor(typeof(BlendUdonParticles)), CanEditMultipleObjects]
    class BlendUdonParticlesEditor : BlendUdonEditor
    {
        // like Unity's Particle System: what is selected (and the particles under it) plays in the Scene view
        static readonly System.Collections.Generic.List<BlendUdonParticles> previewing = new System.Collections.Generic.List<BlendUdonParticles>();
        static bool stoppedByUser; // Stop Preview holds until the selection changes
        static double last;

        [InitializeOnLoadMethod]
        static void Hook()
        {
            Selection.selectionChanged -= OnSelection;
            Selection.selectionChanged += OnSelection;
            EditorApplication.delayCall += OnSelection; // after a domain reload, keep playing what's selected
        }

        static void OnSelection()
        {
            stoppedByUser = false;
            AutoPreview();
        }

        static System.Collections.Generic.List<BlendUdonParticles> Selected() =>
            Selection.gameObjects.Where(g => !EditorUtility.IsPersistent(g))
                .SelectMany(g => g.GetComponentsInChildren<BlendUdonParticles>()).Distinct().ToList();

        static void AutoPreview()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            // only baked systems: selecting must never write assets
            var want = stoppedByUser ? new System.Collections.Generic.List<BlendUdonParticles>()
                : Selected().Where(p => p.state && p.particleRenderer).ToList();
            foreach (var p in previewing.Where(p => !want.Contains(p)).ToArray()) Stop(p);
            foreach (var p in want.Where(p => !previewing.Contains(p))) Start(p);
        }

        public override void OnInspectorGUI()
        {
            var p = (BlendUdonParticles)target;
            if (!Application.isPlaying && targets.Length == 1) PreviewBar(p);
            string before = Baked();
            base.OnInspectorGUI();
            if (Application.isPlaying || Baked() == before) return;
            foreach (BlendUdonParticles t in targets)
            {
                bool was = previewing.Contains(t);
                if (was) Stop(t);
                if (t.renderAs == BlendUdonRenderAs.Halo || t.instanceMesh) Bake(t);
                if (was) Start(t);
            }
        }

        // the settings that need a bake
        string Baked() => string.Join("|", targets.Cast<BlendUdonParticles>().Select(t =>
            $"{t.number} {t.emitFrom} {t.renderAs} {(t.instanceMesh ? t.instanceMesh.GetInstanceID() : 0)} {t.shape == BlendUdonParticleShape.Mesh}"));

        internal static void Bake(BlendUdonParticles t)
        {
            t.GetType().GetMethod("Bake", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(t, null);
            UdonSharpEditorUtility.CopyProxyToUdon(t);
        }

        // ------------------------------------------------------------------ preview

        static void PreviewBar(BlendUdonParticles p)
        {
            bool on = previewing.Contains(p);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(on ? "■  Stop Preview" : "▶  Preview", GUILayout.Height(24f)))
                {
                    if (on) { stoppedByUser = true; AutoPreview(); }
                    else { stoppedByUser = false; StartPreview(p); }
                    GUIUtility.ExitGUI();
                }
                using (new EditorGUI.DisabledScope(!on))
                {
                    if (GUILayout.Button("Restart", GUILayout.Height(24f), GUILayout.Width(70f))) p.ResetSimulation();
                    if (GUILayout.Button(new GUIContent("Emit 30", "Emit(30): what a Burst does at runtime."), GUILayout.Height(24f), GUILayout.Width(70f))) p.Emit(30);
                }
            }
            if (!p.state || !p.particleRenderer)
                EditorGUILayout.HelpBox("Not baked yet: Preview or ⋮ → Bake Particles makes the particle renderer.", MessageType.Info);
        }

        // Preview button and new systems: bakes first if needed
        static void StartPreview(BlendUdonParticles p)
        {
            if (!p.state || !p.particleRenderer) Bake(p);
            if (!previewing.Contains(p)) Start(p);
        }

        static void Start(BlendUdonParticles p)
        {
            if (!p.state || !p.particleRenderer) return;
            p.Init(p.particleRenderer.sharedMaterial);
            if (previewing.Count == 0)
            {
                last = EditorApplication.timeSinceStartup;
                EditorApplication.update += Tick;
            }
            previewing.Add(p);
        }

        static void Tick()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { foreach (var p in previewing.ToArray()) Stop(p); return; }
            foreach (var p in previewing.ToArray())
                if (!p || !p.state || !p.isActiveAndEnabled) Stop(p);
            double now = EditorApplication.timeSinceStartup;
            float dt = (float)(now - last);
            last = now;
            foreach (var p in previewing) p.Step(dt);
            EditorApplication.QueuePlayerLoopUpdate(); // runs the Custom Render Texture update while the editor is idle
            SceneView.RepaintAll();
        }

        static void Stop(BlendUdonParticles p)
        {
            previewing.Remove(p);
            if (previewing.Count == 0) EditorApplication.update -= Tick;
            if (p && p.state && p.particleRenderer)
            {
                p.ResetSimulation(); // clear what's in the air
                p.Step(0f);
                EditorApplication.QueuePlayerLoopUpdate();
                SceneView.RepaintAll();
            }
        }

        // ------------------------------------------------------------------ bursts

        protected override bool DrawField(SerializedProperty p)
        {
            if (p.name != "bursts" || targets.Length != 1) return false;
            EditorGUILayout.LabelField(new GUIContent("Bursts", "Particles emitted at once, at Time seconds into Duration. " +
                "Interval > 0 repeats it Cycles times (0 = until Duration ends)."), EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
                foreach (var h in new[] { "Time", "Count", "Cycles", "Interval" })
                    GUILayout.Label(h, EditorStyles.miniLabel, GUILayout.MinWidth(40f));
            int remove = -1;
            for (int i = 0; i < p.arraySize; i++)
            {
                var e = p.GetArrayElementAtIndex(i);
                Vector4 b = e.vector4Value;
                using (new EditorGUILayout.HorizontalScope())
                {
                    b.x = Mathf.Max(0f, EditorGUILayout.FloatField(b.x, GUILayout.MinWidth(40f)));
                    b.y = Mathf.Max(0, EditorGUILayout.IntField((int)b.y, GUILayout.MinWidth(40f)));
                    b.z = Mathf.Max(0, EditorGUILayout.IntField((int)b.z, GUILayout.MinWidth(40f)));
                    b.w = Mathf.Max(0f, EditorGUILayout.FloatField(b.w, GUILayout.MinWidth(40f)));
                    if (GUILayout.Button(new GUIContent("✕", "Remove"), EditorStyles.miniButton, GUILayout.Width(24f))) remove = i;
                }
                e.vector4Value = b;
            }
            if (remove >= 0) p.DeleteArrayElementAtIndex(remove);
            if (GUILayout.Button("＋  Add Burst", EditorStyles.miniButton))
            {
                p.arraySize++;
                p.GetArrayElementAtIndex(p.arraySize - 1).vector4Value = new Vector4(0f, 30f, 1f, 0.1f);
            }
            return true;
        }

        // ------------------------------------------------------------------ create

        [MenuItem("GameObject/Blend Property/Physics/Particle System", false, 10)]
        static void Create(MenuCommand command)
        {
            var go = new GameObject("Particle System");
            GameObjectUtility.SetParentAndAlign(go, command.context as GameObject);
            if (!(command.context is GameObject) && SceneView.lastActiveSceneView) go.transform.position = SceneView.lastActiveSceneView.pivot;
            Undo.RegisterCreatedObjectUndo(go, "Particle System");
            var p = (BlendUdonParticles)UdonSharpUndo.AddComponent(go, typeof(BlendUdonParticles));
            // a small fountain of sparks that fade out
            p.shape = BlendUdonParticleShape.Cone;
            p.shapeRadius = 0.1f;
            p.number = 1000;
            p.lifetime = 2f;
            p.normal = 3f;
            p.speedRandom = 0.3f;
            p.size = 0.08f;
            p.sizeRandom = 0.5f;
            p.gravity = new Vector3(0f, -2f, 0f);
            p.useColorOverLifetime = true;
            p.colorOverLifetime = new Gradient();
            p.colorOverLifetime.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.1f), new GradientAlphaKey(0f, 1f) });
            Bake(p);
            Selection.activeGameObject = go;
            StartPreview(p);
        }
    }
}
