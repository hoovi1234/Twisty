using System;
using UnityEngine;

namespace Twisty.Network;

/// <summary>What a shared menu's or camera's place is measured from, so that it moves with its owner between two messages.</summary>
internal enum ShareAnchor : byte
{
    World,
    /// <summary>Fixed to a hand, turning with it.</summary>
    LeftHand,
    RightHand,
    /// <summary>Fixed to the owner, turning with the way they face.</summary>
    Body,
    /// <summary>Goes where the owner goes, but doesn't turn with them.</summary>
    AtBody,
    AtLeftHand,
    AtRightHand,
}

/// <summary>A menu or camera that is out: its size, and where it is from its anchor (metres in the world, whatever the owner's size).</summary>
internal struct ShareItem
{
    public bool Out;
    public ShareAnchor Anchor;
    public float Scale;
    public Vector3 Pos;
    public Quaternion Rot;
}

/// <summary>One demonstration bot: enough to walk it the same way on the other side.</summary>
internal struct ShareBot
{
    public byte Id, Name, Color, Move, Verdict;
    public bool Waving, Flying;
    public Vector3 Position;
    public Vector2 Velocity;      // x and z
    public float Yaw, Altitude, LookYaw, LookPitch;
}

/// <summary>
/// Everything one Twisty user shows another: their theme, their menu, their hand camera and their demonstration bots. Always
/// the whole of it, so a lost message or a late joiner needs nothing special. What is on the menu is not in it, only which
/// page it is on, and nothing in it is text. Pure maths with no engine calls, so <see cref="Write"/> and
/// <see cref="TryRead"/> can be run against each other, and against junk, outside the game: do that when changing them, and
/// raise <see cref="Protocol"/>.
/// </summary>
internal sealed class ShareState
{
    internal const byte Protocol = 1;
    internal const int MaxBots = 6, Pages = 6, Styles = 3, CameraModes = 4, BotNames = 10, BotColors = 10, BotMoves = 5, BotVerdicts = 3;
    internal const int MaxLength = HeadLength + 2 * ItemLength + MaxBots * BotLength;

    private const int HeadLength = 6, ItemLength = 24, BotLength = 25;
    private const float MinScale = 0.05f, MaxScale = 20f;
    private const float MaxOffset = 40f;         // from a hand or a body; a floating menu drifts after someone who is flung
    private const float MaxWorld = 50000f;
    private const float Turn = 32767f / Mathf.PI, Centi = 100f, Look = 80f;

    public byte Style;
    public Color32 Accent;
    public ShareItem Menu, Camera;
    public byte Page, CameraMode;
    public bool Recording;
    public readonly ShareBot[] Bots = new ShareBot[MaxBots];
    public int BotCount;

    /// <summary>Nothing is out, so there is nothing to show.</summary>
    public bool Empty => !Menu.Out && !Camera.Out && BotCount == 0;

    public void Clear()
    {
        Menu = default;
        Camera = default;
        Recording = false;
        BotCount = 0;
    }

    // ------------------------------------------------------------------ writing

    /// <summary>Fills <paramref name="to"/> (at least <see cref="MaxLength"/> long) and returns how much of it is used.</summary>
    public int Write(byte[] to)
    {
        int at = 0;
        to[at++] = Protocol;
        to[at++] = (byte)((Menu.Out ? 1 : 0) | (Camera.Out ? 2 : 0) | (BotCount << 2));
        to[at++] = Style;
        to[at++] = Accent.r;
        to[at++] = Accent.g;
        to[at++] = Accent.b;
        if (Menu.Out)
            WriteItem(to, ref at, Menu, Page);
        if (Camera.Out)
            WriteItem(to, ref at, Camera, (byte)(CameraMode | (Recording ? 0x80 : 0)));
        for (int i = 0; i < BotCount; i++)
        {
            ref ShareBot b = ref Bots[i];
            to[at++] = b.Id;
            to[at++] = (byte)(b.Name | (b.Color << 4));
            to[at++] = (byte)(b.Move | (b.Verdict << 3) | (b.Waving ? 0x40 : 0) | (b.Flying ? 0x80 : 0));
            WriteVector(to, ref at, b.Position);
            WriteShort(to, ref at, b.Velocity.x * Centi);
            WriteShort(to, ref at, b.Velocity.y * Centi);
            WriteShort(to, ref at, Wrap(b.Yaw) * Turn);
            WriteShort(to, ref at, b.Altitude * Centi);
            to[at++] = (byte)(sbyte)Mathf.Clamp(b.LookYaw * Look, -127f, 127f);
            to[at++] = (byte)(sbyte)Mathf.Clamp(b.LookPitch * Look, -127f, 127f);
        }
        return at;
    }

    private static void WriteItem(byte[] to, ref int at, in ShareItem item, byte extra)
    {
        to[at++] = (byte)item.Anchor;
        to[at++] = extra;
        WriteShort(to, ref at, item.Scale * 1000f);
        WriteVector(to, ref at, item.Pos);
        // The same turn has two quaternions: the one with w up front, so standing still always writes the same bytes.
        float s = item.Rot.w < 0f ? -32767f : 32767f;
        WriteShort(to, ref at, item.Rot.x * s);
        WriteShort(to, ref at, item.Rot.y * s);
        WriteShort(to, ref at, item.Rot.z * s);
        WriteShort(to, ref at, item.Rot.w * s);
    }

    private static void WriteVector(byte[] to, ref int at, Vector3 v)
    {
        // Whole millimetres.
        WriteInt(to, ref at, v.x);
        WriteInt(to, ref at, v.y);
        WriteInt(to, ref at, v.z);
    }

    private static void WriteInt(byte[] to, ref int at, float metres)
    {
        int v = Mathf.RoundToInt(Mathf.Clamp(metres, -MaxWorld, MaxWorld) * 1000f);
        to[at++] = (byte)v;
        to[at++] = (byte)(v >> 8);
        to[at++] = (byte)(v >> 16);
        to[at++] = (byte)(v >> 24);
    }

    private static void WriteShort(byte[] to, ref int at, float value)
    {
        int v = Mathf.RoundToInt(Mathf.Clamp(value, -32767f, 32767f));
        to[at++] = (byte)v;
        to[at++] = (byte)(v >> 8);
    }

    // ------------------------------------------------------------------ reading

    /// <summary>
    /// Reads what someone else sent, which can be anything: false when it isn't a whole, sensible message of this
    /// <see cref="Protocol"/> (this state is then half filled; don't use it). Never throws.
    /// </summary>
    public bool TryRead(byte[]? from, int start, int length)
    {
        if (from == null || start < 0 || length < HeadLength || length > MaxLength || start > from.Length - length || from[start] != Protocol)
            return false;
        int at = start + 1;
        int parts = from[at++];
        BotCount = parts >> 2;
        Style = from[at++];
        Accent = new Color32(from[at], from[at + 1], from[at + 2], 255);
        at += 3;
        Menu = default;
        Camera = default;
        Recording = false;
        if (BotCount > MaxBots || Style >= Styles
            || length != HeadLength + ((parts & 1) != 0 ? ItemLength : 0) + ((parts & 2) != 0 ? ItemLength : 0) + BotCount * BotLength)
            return false;

        if ((parts & 1) != 0)
        {
            if (!ReadItem(from, ref at, ref Menu, out Page) || Page >= Pages)
                return false;
        }
        if ((parts & 2) != 0)
        {
            if (!ReadItem(from, ref at, ref Camera, out byte extra))
                return false;
            Recording = (extra & 0x80) != 0;
            CameraMode = (byte)(extra & 0x7F);
            if (CameraMode >= CameraModes)
                return false;
        }
        for (int i = 0; i < BotCount; i++)
        {
            ref ShareBot b = ref Bots[i];
            b.Id = from[at++];
            b.Name = (byte)(from[at] & 15);
            b.Color = (byte)(from[at++] >> 4);
            b.Move = (byte)(from[at] & 7);
            b.Verdict = (byte)((from[at] >> 3) & 7);
            b.Waving = (from[at] & 0x40) != 0;
            b.Flying = (from[at++] & 0x80) != 0;
            b.Position = ReadVector(from, ref at);
            b.Velocity.x = ReadShort(from, ref at) / Centi;
            b.Velocity.y = ReadShort(from, ref at) / Centi;
            b.Yaw = ReadShort(from, ref at) / Turn;
            b.Altitude = ReadShort(from, ref at) / Centi;
            b.LookYaw = (sbyte)from[at++] / Look;
            b.LookPitch = (sbyte)from[at++] / Look;
            if (b.Name >= BotNames || b.Color >= BotColors || b.Move >= BotMoves || b.Verdict >= BotVerdicts
                || !Within(b.Position, MaxWorld) || b.Altitude < 0f || b.Altitude > 20f
                || b.Velocity.x * b.Velocity.x + b.Velocity.y * b.Velocity.y > 400f)
                return false;
            for (int j = 0; j < i; j++)
            {
                if (Bots[j].Id == b.Id)
                    return false;
            }
        }
        return true;
    }

    private static bool ReadItem(byte[] from, ref int at, ref ShareItem item, out byte extra)
    {
        item.Anchor = (ShareAnchor)from[at++];
        extra = from[at++];
        item.Scale = ReadShort(from, ref at) / 1000f;
        item.Pos = ReadVector(from, ref at);
        float x = ReadShort(from, ref at), y = ReadShort(from, ref at), z = ReadShort(from, ref at), w = ReadShort(from, ref at);
        float n = Mathf.Sqrt(x * x + y * y + z * z + w * w);
        if (item.Anchor > ShareAnchor.AtRightHand || n < 30000f || n > 35000f || !Fits(item))
            return false;
        item.Rot = new Quaternion(x / n, y / n, z / n, w / n);
        item.Out = true;
        return true;
    }

    /// <summary>
    /// Its size and distance are ones the other side takes. The sender leaves out what isn't, as one thing that is too far off
    /// would have the whole message refused.
    /// </summary>
    internal static bool Fits(in ShareItem item) =>
        item.Scale >= MinScale && item.Scale <= MaxScale && Within(item.Pos, item.Anchor == ShareAnchor.World ? MaxWorld : MaxOffset);

    private static Vector3 ReadVector(byte[] from, ref int at)
    {
        float x = ReadInt(from, ref at), y = ReadInt(from, ref at), z = ReadInt(from, ref at);
        return new Vector3(x, y, z);
    }

    private static float ReadInt(byte[] from, ref int at)
    {
        int v = from[at] | (from[at + 1] << 8) | (from[at + 2] << 16) | (from[at + 3] << 24);
        at += 4;
        return v / 1000f;
    }

    private static int ReadShort(byte[] from, ref int at)
    {
        int v = (short)(from[at] | (from[at + 1] << 8));
        at += 2;
        return v;
    }

    private static bool Within(Vector3 v, float limit) => Math.Abs(v.x) <= limit && Math.Abs(v.y) <= limit && Math.Abs(v.z) <= limit;

    private static float Wrap(float radians)
    {
        radians %= 2f * Mathf.PI;
        return radians > Mathf.PI ? radians - 2f * Mathf.PI : radians < -Mathf.PI ? radians + 2f * Mathf.PI : radians;
    }
}
