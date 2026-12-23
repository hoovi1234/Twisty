using System.Collections.Generic;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// Pixel-art page icons for the side strip of the Sakuraa and Wood styles, matching the game's pixel font. Each is a small mesh (one
/// quad per run of lit pixels) drawn with the shared solid material and tinted per renderer, so there is no texture to
/// load or filter and the edges stay sharp up close.
/// </summary>
internal static class TabIcons
{
    private const int Grid = 12;

    // In TabletController.Page order; '#' is lit, top row first.
    private static readonly string[][] Art =
    {
        new[]   // PLAYERS: two of them
        {
            "............",
            "...###..##..",
            "..#####.###.",
            "..#####.###.",
            "...###..##..",
            "............",
            ".#######.##.",
            "#########.##",
            "#########.##",
            "#########.##",
            "#########.##",
            "............",
        },
        new[]   // INSPECT: magnifying glass
        {
            "...#####....",
            "..##...##...",
            ".##.....##..",
            ".#.......#..",
            ".#.......#..",
            ".##.....##..",
            "..##...##...",
            "...#######..",
            "........###.",
            ".........###",
            "..........##",
            "............",
        },
        new[]   // LOBBY: arrow into a door
        {
            ".....#######",
            ".....#.....#",
            "...........#",
            "....#......#",
            "....##.....#",
            "#######....#",
            "#######....#",
            "....##.....#",
            "....#......#",
            "...........#",
            ".....#.....#",
            ".....#######",
        },
        new[]   // WORLD: sun
        {
            ".....##.....",
            ".#...##...#.",
            "..#......#..",
            "....####....",
            "...######...",
            "##.######.##",
            "##.######.##",
            "...######...",
            "....####....",
            "..#......#..",
            ".#...##...#.",
            ".....##.....",
        },
        new[]   // SETTINGS: gear
        {
            "....####....",
            ".##.####.##.",
            ".##########.",
            "..########..",
            "####....####",
            "###......###",
            "###......###",
            "####....####",
            "..########..",
            ".##########.",
            ".##.####.##.",
            "....####....",
        },
        new[]   // THEME: cherry blossom
        {
            ".....##.....",
            "....####....",
            "....####....",
            ".##.####.##.",
            "#####..#####",
            "#####..#####",
            ".####..####.",
            "...######...",
            "..########..",
            "..###..###..",
            ".####..####.",
            "..##....##..",
        },
    };

    private static readonly string[] ArrowArt =   // pointing right
    {
        "............",
        "...##.......",
        "...####.....",
        "...######...",
        "...########.",
        "...#########",
        "...#########",
        "...########.",
        "...######...",
        "...####.....",
        "...##.......",
        "............",
    };

    private static readonly Dictionary<int, Mesh> s_meshes = new();
    private static Mesh? s_arrow;

    /// <summary>An arrow pointing right, 1 × 1 like the page icons (scale x by -1 for left). Cached; shared.</summary>
    public static Mesh Arrow
    {
        get
        {
            if (s_arrow == null)
                s_arrow = Build(ArrowArt);
            return s_arrow;
        }
    }

    /// <summary>A page's icon: 1 × 1, centred, in the XY plane facing -Z. Cached; shared.</summary>
    public static Mesh Get(TabletController.Page page)
    {
        int index = Mathf.Clamp((int)page, 0, Art.Length - 1);
        if (s_meshes.TryGetValue(index, out Mesh? cached) && cached != null)
            return cached;
        Mesh mesh = Build(Art[index]);
        s_meshes[index] = mesh;
        return mesh;
    }

    private static Mesh Build(string[] rows)
    {
        var verts = new List<Vector3>();
        var tris = new List<int>();
        const float px = 1f / Grid;
        for (int row = 0; row < rows.Length; row++)
        {
            string line = rows[row];
            float top = 0.5f - row * px;
            for (int x = 0; x < line.Length; x++)
            {
                if (line[x] != '#')
                    continue;
                int start = x;
                while (x + 1 < line.Length && line[x + 1] == '#')
                    x++;
                float left = start * px - 0.5f, right = (x + 1) * px - 0.5f;
                int v = verts.Count;
                verts.Add(new Vector3(left, top - px, 0f));
                verts.Add(new Vector3(left, top, 0f));
                verts.Add(new Vector3(right, top, 0f));
                verts.Add(new Vector3(right, top - px, 0f));
                // Clockwise seen from -Z, like the panel meshes.
                tris.Add(v); tris.Add(v + 1); tris.Add(v + 2);
                tris.Add(v); tris.Add(v + 2); tris.Add(v + 3);
            }
        }
        var mesh = new Mesh { name = "Twisty_TabIcon", hideFlags = HideFlags.HideAndDontSave };
        mesh.SetVertices(verts);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        mesh.UploadMeshData(true);
        return mesh;
    }
}
