#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Keeps frogAnim on Stand and Run, generates the frog avatar, and puts that avatar on the frog root.
/// </summary>
[InitializeOnLoad]
public static class FrogAnimSetup
{
    const string ControllerPath = "Assets/Racing_Assets/Entities/frog/frogAnim.controller";
    const string ModelPath = "Assets/Racing_Assets/Entities/frog/sketchfabfrog.fbx";
    const string FrogPrefabPath = "Assets/Racing_Assets/Entities/frog/Frog.prefab";
    const string RunningParam = "Running";

    static FrogAnimSetup()
    {
        EditorApplication.delayCall += Ensure;
    }

    static void Ensure()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            return;

        if (AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath) == null)
            return;

        if (EnsureImporter())
        {
            EditorApplication.delayCall += Ensure;
            return;
        }

        AnimatorController controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        Avatar avatar = FindAvatar();
        if (controller == null || avatar == null)
            return;

        bool controllerChanged = EnsureController(controller);
        bool prefabChanged = EnsureFrogPrefab(controller, avatar);

        if (controllerChanged || prefabChanged)
        {
            AssetDatabase.SaveAssets();
            Debug.Log("[FrogAnim] Stand plays while the frog waits. Run plays while it bounces. The avatar is on the frog root.");
        }
    }

    static bool EnsureImporter()
    {
        ModelImporter importer = AssetImporter.GetAtPath(ModelPath) as ModelImporter;
        if (importer == null)
            return false;

        bool changed = false;
        if (importer.animationType != ModelImporterAnimationType.Generic)
        {
            importer.animationType = ModelImporterAnimationType.Generic;
            changed = true;
        }

        if (importer.avatarSetup != ModelImporterAvatarSetup.CreateFromThisModel)
        {
            importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            changed = true;
        }

        ModelImporterClipAnimation[] clips = importer.clipAnimations;
        bool usingDefaults = clips == null || clips.Length == 0;
        if (usingDefaults)
            clips = importer.defaultClipAnimations;

        bool loopsChanged = false;
        if (clips != null)
        {
            for (int i = 0; i < clips.Length; i++)
            {
                if (clips[i].loopTime)
                    continue;
                clips[i].loopTime = true;
                loopsChanged = true;
            }
        }

        if (!changed && !loopsChanged)
            return false;

        if (loopsChanged && clips != null)
            importer.clipAnimations = clips;
        importer.SaveAndReimport();
        return true;
    }

    static bool EnsureController(AnimatorController controller)
    {
        AnimationClip stand = null;
        AnimationClip run = null;
        foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(ModelPath))
        {
            AnimationClip clip = asset as AnimationClip;
            if (clip == null || clip.name.StartsWith("__preview__"))
                continue;

            string n = clip.name.ToLowerInvariant();
            if (n.Contains("stand"))
                stand = clip;
            else if (n.Contains("run") && !n.Contains("stand"))
                run = clip;
        }

        if (stand == null || run == null)
            return false;

        bool changed = false;
        if (controller.layers == null || controller.layers.Length == 0)
        {
            controller.AddLayer("Base Layer");
            changed = true;
        }

        bool hasParam = false;
        foreach (AnimatorControllerParameter p in controller.parameters)
        {
            if (p.name == RunningParam && p.type == AnimatorControllerParameterType.Bool)
                hasParam = true;
        }

        if (!hasParam)
        {
            controller.AddParameter(RunningParam, AnimatorControllerParameterType.Bool);
            changed = true;
        }

        AnimatorStateMachine machine = controller.layers[0].stateMachine;
        AnimatorState standState = FindOrAdd(machine, "Stand", new Vector3(280f, 40f, 0f));
        AnimatorState runState = FindOrAdd(machine, "Run", new Vector3(280f, 140f, 0f));
        if (standState.motion != stand)
        {
            standState.motion = stand;
            changed = true;
        }

        if (runState.motion != run)
        {
            runState.motion = run;
            changed = true;
        }

        if (machine.defaultState != standState)
        {
            machine.defaultState = standState;
            changed = true;
        }

        if (EnsureTransition(standState, runState, AnimatorConditionMode.If))
            changed = true;
        if (EnsureTransition(runState, standState, AnimatorConditionMode.IfNot))
            changed = true;

        ChildAnimatorState[] snapshot = machine.states;
        for (int i = 0; i < snapshot.Length; i++)
        {
            AnimatorState state = snapshot[i].state;
            if (state == null || state == standState || state == runState)
                continue;
            machine.RemoveState(state);
            changed = true;
        }

        if (changed)
            EditorUtility.SetDirty(controller);
        return changed;
    }

    static bool EnsureFrogPrefab(RuntimeAnimatorController controller, Avatar avatar)
    {
        GameObject contents = PrefabUtility.LoadPrefabContents(FrogPrefabPath);
        try
        {
            Animator rootAnim = contents.GetComponent<Animator>();
            bool changed = rootAnim == null;
            if (rootAnim == null)
                rootAnim = contents.AddComponent<Animator>();

            if (rootAnim.runtimeAnimatorController != controller)
            {
                rootAnim.runtimeAnimatorController = controller;
                changed = true;
            }

            if (rootAnim.avatar != avatar)
            {
                rootAnim.avatar = avatar;
                changed = true;
            }

            if (rootAnim.applyRootMotion)
            {
                rootAnim.applyRootMotion = false;
                changed = true;
            }

            if (rootAnim.cullingMode != AnimatorCullingMode.AlwaysAnimate)
            {
                rootAnim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                changed = true;
            }

            Animator[] animators = contents.GetComponentsInChildren<Animator>(true);
            for (int i = 0; i < animators.Length; i++)
            {
                if (animators[i] == null || animators[i].gameObject == contents)
                    continue;
                Object.DestroyImmediate(animators[i], true);
                changed = true;
            }

            if (changed)
                PrefabUtility.SaveAsPrefabAsset(contents, FrogPrefabPath);
            return changed;
        }
        finally
        {
            PrefabUtility.UnloadPrefabContents(contents);
        }
    }

    static Avatar FindAvatar()
    {
        foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(ModelPath))
        {
            if (asset is Avatar avatar)
                return avatar;
        }

        return null;
    }

    static AnimatorState FindOrAdd(AnimatorStateMachine machine, string name, Vector3 position)
    {
        foreach (ChildAnimatorState child in machine.states)
        {
            if (child.state != null && child.state.name == name)
                return child.state;
        }

        return machine.AddState(name, position);
    }

    static bool EnsureTransition(AnimatorState from, AnimatorState to, AnimatorConditionMode mode)
    {
        foreach (AnimatorStateTransition existing in from.transitions)
        {
            if (existing.destinationState == to)
                return false;
        }

        AnimatorStateTransition transition = from.AddTransition(to);
        transition.hasExitTime = false;
        transition.hasFixedDuration = true;
        transition.duration = 0.05f;
        transition.offset = 0f;
        transition.AddCondition(mode, 0f, RunningParam);
        return true;
    }
}
#endif
