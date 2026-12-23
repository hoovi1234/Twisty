using System;
using System.Collections.Generic;
using UnityEngine;

namespace Twisty.Bots;

/// <summary>
/// The gorilla of a demonstration bot: plain objects with the bones and meshes of the game's own player model, copied from
/// the template it makes other players from (which is only read). No game scripts, colliders or network objects, so nothing
/// in the game takes it for a player.
/// </summary>
internal sealed class BotBody
{
    private struct Arm
    {
        public Transform Upper, Fore, Hand;
    }

    private readonly GameObject _go;
    private readonly Transform _source, _root, _body, _head;
    private readonly Dictionary<Transform, Transform> _copies = new();
    private readonly Arm _left, _right;
    private readonly Material _fur;
    private readonly Transform?[] _gripBones = new Transform?[3];
    private readonly Quaternion[] _gripOpen = new Quaternion[3], _gripClosed = new Quaternion[3];
    private float _grip;

    /// <summary>The body's renderer (the hologram bakes it).</summary>
    public SkinnedMeshRenderer Skin { get; }

    /// <summary>The pose the model rests in, for <see cref="BotPose"/>.</summary>
    public BotRest Rest { get; }

    /// <summary>Whether the game's player model is loaded, so a bot can be made.</summary>
    public static bool Available
    {
        get
        {
            VRRigCache cache = VRRigCache.Instance;
            return cache != null && cache.rigTemplate != null;
        }
    }

    public BotBody(string name, Transform parent)
    {
        GameObject template = VRRigCache.Instance.rigTemplate;
        VRRig rig = template.GetComponentInChildren<VRRig>(true);
        GorillaIK ik = rig.GetComponentInChildren<GorillaIK>(true);
        GorillaBodyRenderer look = rig.bodyRenderer != null ? rig.bodyRenderer : rig.GetComponentInChildren<GorillaBodyRenderer>(true);
        SkinnedMeshRenderer body = look.bodyDefault;
        _source = rig.transform;

        _go = new GameObject(name);
        _root = _go.transform;
        try
        {
            // At the origin while it is put together, so world space is the model's own space.
            _root.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            _body = Copy(ik.bodyBone);
            _head = Copy(ik.headBone);
            _left = new Arm { Upper = Copy(ik.leftUpperArm), Fore = Copy(ik.leftLowerArm), Hand = Copy(ik.leftHand) };
            _right = new Arm { Upper = Copy(ik.rightUpperArm), Fore = Copy(ik.rightLowerArm), Hand = Copy(ik.rightHand) };

            Skin = CopySkin(body);
            Material[] materials = body.sharedMaterials;
            Material? fur = rig.materialsToChangeTo != null && rig.materialsToChangeTo.Length > 0 ? rig.materialsToChangeTo[0] : null;
            _fur = new Material(fur != null ? fur : materials[0]) { name = "Twisty_BotFur", hideFlags = HideFlags.HideAndDontSave };
            materials[0] = _fur;
            Skin.sharedMaterials = materials;
            if (look.faceRenderer != null)
                CopyFace(look.faceRenderer);
            CopyGrip(rig.rightMiddle);

            Rest = new BotRest
            {
                Body = _body.position,
                BodyRot = _body.rotation,
                HeadRot = _head.rotation,
                Left = Measure(_left, "L"),
                Right = Measure(_right, "R"),
            };
            _root.SetParent(parent, false);
        }
        catch
        {
            Destroy();
            throw;
        }
        _copies.Clear();
    }

    public void Destroy()
    {
        if (_go != null)
            UnityEngine.Object.Destroy(_go);
        if (_fur != null)
            UnityEngine.Object.Destroy(_fur);
    }

    public void SetColor(Color color) => _fur.color = color;

    /// <summary>Puts the bones where the pose has them. <paramref name="grip"/> closes the right hand (0 to 1).</summary>
    public void Apply(BotPose pose, float grip)
    {
        _root.SetPositionAndRotation(pose.Root, pose.RootRot);
        _body.rotation = pose.BodyRot;
        _head.rotation = pose.HeadRot;
        Apply(_left, pose.Left);
        Apply(_right, pose.Right);

        if (Mathf.Abs(grip - _grip) < 0.01f)
            return;
        _grip = grip;
        for (int i = 0; i < _gripBones.Length; i++)
        {
            Transform? bone = _gripBones[i];
            if (bone != null)
                bone.localRotation = Quaternion.Slerp(_gripOpen[i], _gripClosed[i], grip);
        }
    }

    private static void Apply(in Arm arm, in BotPose.ArmPose pose)
    {
        arm.Upper.rotation = pose.Upper;
        arm.Fore.rotation = pose.Fore;
        arm.Hand.SetPositionAndRotation(pose.Wrist, pose.Hand);
    }

    // ------------------------------------------------------------------ copying the model

    /// <summary>This gorilla's own copy of one of the model's bones, with the bones above it.</summary>
    private Transform Copy(Transform source)
    {
        if (ReferenceEquals(source, _source))
            return _root;
        if (_copies.TryGetValue(source, out Transform copy))
            return copy;
        if (source.parent == null)
            throw new InvalidOperationException("Bone outside the player model: " + source.name);
        Transform parent = Copy(source.parent);
        var go = new GameObject(source.name) { layer = source.gameObject.layer };
        copy = go.transform;
        copy.SetParent(parent, false);
        copy.localPosition = source.localPosition;
        copy.localRotation = source.localRotation;
        copy.localScale = source.localScale;
        _copies[source] = copy;
        return copy;
    }

    private SkinnedMeshRenderer CopySkin(SkinnedMeshRenderer source)
    {
        Transform[] bones = source.bones;
        for (int i = 0; i < bones.Length; i++)
        {
            if (bones[i] != null)
                bones[i] = Copy(bones[i]);
        }
        SkinnedMeshRenderer skin = Copy(source.transform).gameObject.AddComponent<SkinnedMeshRenderer>();
        skin.sharedMesh = source.sharedMesh;
        skin.bones = bones;
        if (source.rootBone != null)
            skin.rootBone = Copy(source.rootBone);
        skin.localBounds = source.localBounds;
        skin.quality = source.quality;
        Match(source, skin);
        return skin;
    }

    private void CopyFace(MeshRenderer source)
    {
        MeshFilter mesh = source.GetComponent<MeshFilter>();
        if (mesh == null)
            return;
        GameObject go = Copy(source.transform).gameObject;
        go.AddComponent<MeshFilter>().sharedMesh = mesh.sharedMesh;
        MeshRenderer face = go.AddComponent<MeshRenderer>();
        face.sharedMaterials = source.sharedMaterials;
        Match(source, face);
    }

    private static void Match(Renderer from, Renderer to)
    {
        to.shadowCastingMode = from.shadowCastingMode;
        to.receiveShadows = from.receiveShadows;
        to.lightProbeUsage = from.lightProbeUsage;
        to.reflectionProbeUsage = from.reflectionProbeUsage;
    }

    /// <summary>The middle finger, with the game's own closed position for it.</summary>
    private void CopyGrip(VRMapMiddle finger)
    {
        if (finger == null)
            return;
        Take(0, finger.fingerBone1, finger.closedAngle1);
        Take(1, finger.fingerBone2, finger.closedAngle2);
        Take(2, finger.fingerBone3, finger.closedAngle3);
    }

    private void Take(int i, Transform bone, Vector3 closed)
    {
        if (bone == null)
            return;
        _gripBones[i] = Copy(bone);
        _gripOpen[i] = bone.localRotation;
        _gripClosed[i] = Quaternion.Euler(closed);
    }

    private BotRest.Arm Measure(in Arm arm, string side)
    {
        Transform finger = arm.Hand.Find("palm.02." + side + "/f_middle.01." + side);
        Transform thumb = arm.Hand.Find("palm.01." + side + "/thumb.01." + side);
        if (finger == null || thumb == null)
            throw new InvalidOperationException("The player model's hand has changed.");
        return new BotRest.Arm
        {
            Shoulder = Quaternion.Inverse(_body.rotation) * (arm.Upper.position - _body.position),
            Upper = Quaternion.Inverse(_body.rotation) * arm.Upper.rotation,
            Elbow = Quaternion.Inverse(arm.Upper.rotation) * (arm.Fore.position - arm.Upper.position),
            Fore = Quaternion.Inverse(arm.Upper.rotation) * arm.Fore.rotation,
            Wrist = Quaternion.Inverse(arm.Fore.rotation) * (arm.Hand.position - arm.Fore.position),
            Finger = Quaternion.Inverse(arm.Hand.rotation) * (finger.position - arm.Hand.position),
            Thumb = Quaternion.Inverse(arm.Hand.rotation) * (thumb.position - arm.Hand.position),
        };
    }
}
