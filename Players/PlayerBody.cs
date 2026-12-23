using Twisty.UI;
using UnityEngine;

namespace Twisty.Players;

/// <summary>Where a player's gorilla is right now, the same for real players (their rig) and demonstration bots.</summary>
internal struct PlayerBody
{
    /// <summary>The rig's own position, the middle of the body, and the head.</summary>
    public Vector3 Root, Middle, Head;
    public Vector3 Forward;
    public float Scale;

    /// <summary>False when the gorilla isn't in the world (or hidden with its object).</summary>
    public static bool TryGet(PlayerInfo? info, out PlayerBody body)
    {
        body = default;
        if (info == null)
            return false;
        if (info.Bot != null)
        {
            body.Root = info.Bot.Root;
            body.Head = info.Bot.Head;
            body.Middle = info.Bot.Middle;
            body.Forward = info.Bot.Forward;
            body.Scale = 1f;
            return true;
        }

        VRRig? rig = info.Rig;
        if (rig == null || rig.isOfflineVRRig || !rig.gameObject.activeInHierarchy)
            return false;
        float scale = rig.scaleFactor;
        body.Scale = scale > 0.01f && scale <= 50f ? scale : 1f;
        body.Root = rig.transform.position;
        body.Forward = rig.transform.forward;
        body.Middle = LaserPointer.BodyPosition(rig);
        body.Head = LaserPointer.TryHeadPosition(rig, out Vector3 head) ? head : body.Middle + Vector3.up * (0.35f * body.Scale);
        return true;
    }

    /// <summary>The renderer whose mesh is the gorilla's body, or null.</summary>
    public static SkinnedMeshRenderer? Skin(PlayerInfo info)
    {
        if (info.Bot != null)
            return info.Bot.Skin;
        VRRig? rig = info.Rig;
        if (rig == null)
            return null;
        SkinnedMeshRenderer? skin = rig.bodyRenderer != null ? rig.bodyRenderer.ActiveBody : null;
        return skin != null ? skin : rig.mainSkin;
    }
}
