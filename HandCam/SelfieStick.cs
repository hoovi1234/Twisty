using Twisty.UI;
using UnityEngine;

namespace Twisty.HandCam;

/// <summary>
/// The vlog mode's selfie stick: a rubber grip, two telescoping metal sections and a clamp, from one generated
/// cylinder mesh with lit materials (it is a solid object in the world, not glass). It sits on Twisty's UI layer, so
/// the camera leaves it out of shots, and it has no colliders.
/// </summary>
internal static class SelfieStick
{
    private const float GripLength = 0.13f, ClampLength = 0.02f;
    private const float GripRadius = 0.016f, MidRadius = 0.0095f, TipRadius = 0.0068f, ClampRadius = 0.012f;

    private static Mesh? s_cylinder;
    private static Material? s_metal, s_rubber;

    /// <summary>Builds the stick under <paramref name="parent"/>; place it with <see cref="Layout"/>.</summary>
    public static Transform Build(Transform parent)
    {
        var root = new GameObject("SelfieStick").transform;
        root.SetParent(parent, false);
        Segment(root, "Grip", Rubber());
        Segment(root, "Mid", Metal());
        Segment(root, "Tip", Metal());
        Segment(root, "Clamp", Rubber());
        return root;
    }

    /// <summary>Lays the stick out along <paramref name="dir"/> from <paramref name="from"/>, <paramref name="length"/> metres long.</summary>
    public static void Layout(Transform root, Vector3 from, Vector3 dir, float length, float scale)
    {
        root.SetPositionAndRotation(from, Quaternion.FromToRotation(Vector3.up, dir));
        root.localScale = Vector3.one;
        float grip = Mathf.Min(GripLength * scale, length * 0.4f);
        float clamp = ClampLength * scale;
        float rest = Mathf.Max(0.01f, length - grip - clamp);
        float mid = rest * 0.55f;
        Place(root.GetChild(0), 0f, grip, GripRadius * scale);
        Place(root.GetChild(1), grip - 0.01f * scale, mid + 0.01f * scale, MidRadius * scale);
        Place(root.GetChild(2), grip + mid - 0.01f * scale, rest - mid + 0.01f * scale, TipRadius * scale);
        Place(root.GetChild(3), length - clamp, clamp, ClampRadius * scale);
    }

    private static void Place(Transform seg, float start, float length, float radius)
    {
        seg.localPosition = new Vector3(0f, start, 0f);
        seg.localScale = new Vector3(radius * 2f, length, radius * 2f);
    }

    private static void Segment(Transform parent, string name, Material material)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.layer = GlassTheme.Layer;
        go.AddComponent<MeshFilter>().sharedMesh = Cylinder();
        MeshRenderer r = go.AddComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
    }

    /// <summary>Unit cylinder: diameter 1, from y 0 to y 1, 20 sides, capped, smooth sides.</summary>
    private static Mesh Cylinder()
    {
        if (s_cylinder != null)
            return s_cylinder;
        const int sides = 20;
        var v = new Vector3[sides * 2 + (sides + 1) * 2];
        var n = new Vector3[v.Length];
        var t = new int[sides * 6 + sides * 6];
        for (int i = 0; i < sides; i++)
        {
            float a = i * Mathf.PI * 2f / sides;
            var dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            v[i] = dir * 0.5f;
            v[i + sides] = dir * 0.5f + Vector3.up;
            n[i] = n[i + sides] = dir;
            int j = (i + 1) % sides, k = i * 6;
            t[k] = i; t[k + 1] = i + sides; t[k + 2] = j;
            t[k + 3] = j; t[k + 4] = i + sides; t[k + 5] = j + sides;
        }
        int bottom = sides * 2, top = bottom + sides + 1, c = sides * 6;
        v[bottom + sides] = Vector3.zero;
        v[top + sides] = Vector3.up;
        n[bottom + sides] = Vector3.down;
        n[top + sides] = Vector3.up;
        for (int i = 0; i < sides; i++)
        {
            v[bottom + i] = v[i];
            v[top + i] = v[i + sides];
            n[bottom + i] = Vector3.down;
            n[top + i] = Vector3.up;
            int j = (i + 1) % sides;
            t[c++] = bottom + sides; t[c++] = bottom + i; t[c++] = bottom + j;
            t[c++] = top + sides; t[c++] = top + j; t[c++] = top + i;
        }
        s_cylinder = new Mesh { name = "Twisty_Cylinder", vertices = v, normals = n, triangles = t, hideFlags = HideFlags.HideAndDontSave };
        s_cylinder.RecalculateBounds();
        return s_cylinder;
    }

    private static Material Metal() => s_metal ??= Lit("Twisty_StickMetal", new Color(0.62f, 0.64f, 0.68f), 0.9f, 0.72f);

    private static Material Rubber() => s_rubber ??= Lit("Twisty_StickRubber", new Color(0.07f, 0.07f, 0.08f), 0f, 0.25f);

    /// <summary>A lit material from the game's own pipeline; flat theme colour if no lit shader is available.</summary>
    private static Material Lit(string name, Color color, float metallic, float smoothness)
    {
        Shader? shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Universal Render Pipeline/Simple Lit") ?? Shader.Find("Standard");
        if (shader == null)
            return GlassTheme.SolidWhite(1);
        var m = new Material(shader) { name = name, hideFlags = HideFlags.HideAndDontSave };
        if (m.HasProperty("_BaseColor"))
            m.SetColor("_BaseColor", color);
        if (m.HasProperty("_Color"))
            m.SetColor("_Color", color);
        if (m.HasProperty("_Metallic"))
            m.SetFloat("_Metallic", metallic);
        if (m.HasProperty("_Smoothness"))
            m.SetFloat("_Smoothness", smoothness);
        if (m.HasProperty("_Glossiness"))
            m.SetFloat("_Glossiness", smoothness);
        return m;
    }
}
