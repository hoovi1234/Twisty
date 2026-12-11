using System;
using GorillaLocomotion;
using UnityEngine;

namespace Twisty.Protection;

/// <summary>
/// Watches your own player. When its position or speed becomes impossible (not a number, tens of kilometres out,
/// or hundreds of metres a second) it lets go of whatever holds you, stops you and puts you back where you last
/// were. This is how the "crash" guns that drag or throw you to infinity work, whatever they abuse to do it. Legit
/// movement never gets close: the game's own launches stop at about 20 m/s.
/// </summary>
internal sealed class CrashGuard : MonoBehaviour
{
    private const float MaxDistance = 20000f;
    private const float MaxSpeed = 300f;
    private const float SaveEvery = 0.25f;
    private const float RecoverEvery = 0.2f;

    private Vector3 _lastGood;
    private bool _hasGood;
    private float _nextSave;
    private float _nextRecover;

    private void LateUpdate()
    {
        try
        {
            if (!Shield.CrashGuardOn)
                return;
            GTPlayer? player = GTPlayer.Instance;
            if (player == null)
                return;
            Rigidbody? body = player.playerRigidBody;
            Vector3 pos = player.transform.position;
            Vector3 vel = body != null ? body.linearVelocity : Vector3.zero;
            float scale = Mathf.Max(1f, player.scale);

            bool bad = !Finite(pos) || pos.sqrMagnitude > MaxDistance * MaxDistance
                || !Finite(vel) || vel.sqrMagnitude > MaxSpeed * MaxSpeed * scale * scale;
            float now = Time.time;
            if (!bad)
            {
                if (now >= _nextSave)
                {
                    _nextSave = now + SaveEvery;
                    _lastGood = pos;
                    _hasGood = true;
                }
                return;
            }
            if (now < _nextRecover)
                return;
            _nextRecover = now + RecoverEvery;
            Recover(player, body);
        }
        catch (Exception ex)
        {
            Log.Once("CrashGuard", ex);
        }
    }

    private void Recover(GTPlayer player, Rigidbody? body)
    {
        // Let go of whatever is pulling: a hand-hold link, or climbing on someone's hand.
        VRRig? rig = VRRig.LocalRig;
        if (rig != null)
        {
            if (rig.leftHandLink != null && rig.leftHandLink.IsLinkActive())
                rig.leftHandLink.BreakLink();
            if (rig.rightHandLink != null && rig.rightHandLink.IsLinkActive())
                rig.rightHandLink.BreakLink();
        }
        if (player.isClimbing && player.CurrentClimber != null)
            player.EndClimbing(player.CurrentClimber, false, false);

        if (body != null)
            body.linearVelocity = Vector3.zero;
        if (_hasGood)
            player.TeleportTo(_lastGood, player.transform.rotation, false, false);
        Shield.Note("Crash attempt: thrown to an impossible place or speed", Shield.LastPusher);
    }

    private static bool Finite(Vector3 v) =>
        !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z)
        && !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);
}
