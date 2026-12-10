using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using GorillaNetworking;
using Photon.Pun;
using UnityEngine;

namespace Twisty.Jarvis;

/// <summary>
/// The things Jarvis may change for the local player, each through the same game code the in-game computer and
/// wardrobe use, so the game's own rules apply: colour (the computer's 0-9 per channel), name (the computer's
/// server-side name check, which can reject it) and cosmetics (the wardrobe button, and only items the account
/// owns). Main thread only. Every method returns a short plain-text result for the AI.
/// </summary>
internal static class JarvisActions
{
    private const int MaxNameLength = 12;
    private const float NameCheckSeconds = 8f;
    private static readonly char[] s_separators = { ' ', '-', '_', '.' };

    // ------------------------------------------------------------------ colour

    internal static string SetColor(int red, int green, int blue)
    {
        GorillaComputer? computer = GorillaComputer.instance;
        GorillaTagger? tagger = GorillaTagger.Instance;
        if (computer == null || tagger == null)
            return "The game isn't ready to change colour yet.";

        float r = Mathf.Clamp(red, 0, 9) / 9f, g = Mathf.Clamp(green, 0, 9) / 9f, b = Mathf.Clamp(blue, 0, 9) / 9f;
        // What the computer's colour screen does after each digit.
        computer.UpdateColor(r, g, b);
        PlayerPrefs.SetFloat("redValue", r);
        PlayerPrefs.SetFloat("greenValue", g);
        PlayerPrefs.SetFloat("blueValue", b);
        tagger.UpdateColor(r, g, b);
        PlayerPrefs.Save();
        NetworkSystem? ns = NetworkSystem.Instance;
        if (ns != null && ns.InRoom && tagger.myVRRig != null)
            tagger.myVRRig.SendRPC("RPC_InitializeNoobMaterial", RpcTarget.All, new object[] { r, g, b });
        return string.Format(CultureInfo.InvariantCulture, "Colour set to red {0}, green {1}, blue {2} (0-9 each).",
            Mathf.Clamp(red, 0, 9), Mathf.Clamp(green, 0, 9), Mathf.Clamp(blue, 0, 9));
    }

    // ------------------------------------------------------------------ name

    /// <summary>Submits a name through the computer's name screen logic and waits for the game's server check.</summary>
    internal static IEnumerator SetName(string requested, Action<string> done)
    {
        GorillaComputer? computer = GorillaComputer.instance;
        if (computer == null)
        {
            done("The game isn't ready to change name yet.");
            yield break;
        }
        if (!KIDManager.HasPermissionToUseFeature(EKIDFeatures.Custom_Nametags))
        {
            done("This account isn't allowed custom names (age settings).");
            yield break;
        }
        if (!computer.NametagsEnabled)
        {
            done("Custom names are turned off on the game's computer (NAME screen). Turn nametags on first.");
            yield break;
        }

        string name = CleanName(requested);
        if (name.Length == 0)
        {
            done("Names need letters or digits.");
            yield break;
        }
        if (string.Equals(name, computer.savedName, StringComparison.Ordinal))
        {
            done("Your name is already " + name + ".");
            yield break;
        }

        string before = computer.savedName ?? "";
        computer.currentName = name;
        computer.CheckAutoBanListForPlayerName(name);

        float until = Time.unscaledTime + NameCheckSeconds;
        while (Time.unscaledTime < until)
        {
            if (string.Equals(computer.savedName, name, StringComparison.Ordinal))
            {
                done("Name changed to " + name + ".");
                yield break;
            }
            if (!string.Equals(computer.currentName, name, StringComparison.Ordinal) || computer.nameCheckRateLimited)
                break;
            yield return null;
        }

        if (computer.nameCheckRateLimited)
            done("The game says too many name changes; try again in a bit.");
        else if (string.Equals(computer.savedName, before, StringComparison.Ordinal))
            done("The game didn't accept " + name + ". Your name is still " + before + ".");
        else
            done("Name is now " + computer.savedName + ".");
    }

    /// <summary>The computer's rules: letters and digits only, upper case, at most 12 characters.</summary>
    internal static string CleanName(string s)
    {
        var sb = new StringBuilder(MaxNameLength);
        foreach (char c in (s ?? "").ToUpperInvariant())
        {
            if (sb.Length == MaxNameLength)
                break;
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                sb.Append(c);
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ cosmetics

    internal static string ListCosmetics(string? query)
    {
        CosmeticsController? cc = CosmeticsController.instance;
        if (cc == null || cc.unlockedCosmetics == null)
            return "The game's cosmetics aren't loaded yet.";

        var sb = new StringBuilder(1024);
        sb.Append("Wearing: ").AppendLine(Worn(cc));
        List<CosmeticsController.CosmeticItem> matches = Matches(cc, query, out _);
        int shown = 0;
        sb.Append(string.IsNullOrWhiteSpace(query) ? "Owned items" : "Owned items matching \"" + query + "\"")
          .Append(" (").Append(matches.Count.ToString(CultureInfo.InvariantCulture)).AppendLine("):");
        foreach (CosmeticsController.CosmeticItem item in matches)
        {
            if (shown++ == 40)
            {
                sb.AppendLine("... and more; ask with a word from the item's name.");
                break;
            }
            sb.Append("- ").Append(Display(item)).Append(" (").Append(item.itemCategory.ToString().ToLowerInvariant()).AppendLine(")");
        }
        return sb.ToString();
    }

    internal static string Equip(string query, bool leftHand)
    {
        CosmeticsController? cc = CosmeticsController.instance;
        if (cc == null || cc.unlockedCosmetics == null)
            return "The game's cosmetics aren't loaded yet.";
        if (!Find(cc, query, out CosmeticsController.CosmeticItem item, out string problem))
            return problem;
        if (IsWorn(cc, item))
            return "Already wearing " + Display(item) + ".";
        cc.PressWardrobeItemButton(item, leftHand);
        return IsWorn(cc, item) ? "Equipped " + Display(item) + "." : "The game didn't equip " + Display(item) + ".";
    }

    internal static string Unequip(string query)
    {
        CosmeticsController? cc = CosmeticsController.instance;
        if (cc == null || cc.unlockedCosmetics == null)
            return "The game's cosmetics aren't loaded yet.";
        if (!Find(cc, query, out CosmeticsController.CosmeticItem item, out string problem))
            return problem;
        if (!IsWorn(cc, item))
            return "Not wearing " + Display(item) + ".";
        cc.PressWardrobeItemButton(item, false);   // the wardrobe button toggles an item that is worn
        return IsWorn(cc, item) ? "The game didn't take off " + Display(item) + "." : "Took off " + Display(item) + ".";
    }

    /// <summary>The player's own name, colour and outfit, for Jarvis's context.</summary>
    internal static string Describe()
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(256);
        GorillaComputer? computer = GorillaComputer.instance;
        if (computer != null)
        {
            sb.Append("The player's name: ").Append(computer.savedName).Append(". Colour (0-9 each): red ")
              .Append(Mathf.RoundToInt(computer.redValue * 9f).ToString(inv)).Append(", green ")
              .Append(Mathf.RoundToInt(computer.greenValue * 9f).ToString(inv)).Append(", blue ")
              .Append(Mathf.RoundToInt(computer.blueValue * 9f).ToString(inv)).AppendLine(".");
        }
        CosmeticsController? cc = CosmeticsController.instance;
        if (cc != null && cc.unlockedCosmetics != null)
            sb.Append("Wearing: ").Append(Worn(cc)).Append(". Owns ").Append(cc.unlockedCosmetics.Count.ToString(inv)).Append(" cosmetics.");
        return sb.ToString();
    }

    private static string Worn(CosmeticsController cc)
    {
        CosmeticsController.CosmeticItem[]? items = cc.currentWornSet?.items;
        if (items == null)
            return "nothing";
        var names = new List<string>();
        foreach (CosmeticsController.CosmeticItem it in items)
        {
            if (!it.isNullItem && !string.IsNullOrEmpty(it.itemName))
                names.Add(Display(it));
        }
        return names.Count == 0 ? "nothing" : string.Join(", ", names);
    }

    private static bool IsWorn(CosmeticsController cc, CosmeticsController.CosmeticItem item)
    {
        CosmeticsController.CosmeticItem[]? items = cc.currentWornSet?.items;
        if (items == null)
            return false;
        foreach (CosmeticsController.CosmeticItem it in items)
        {
            if (!it.isNullItem && string.Equals(it.itemName, item.itemName, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static string Display(CosmeticsController.CosmeticItem it) =>
        !string.IsNullOrEmpty(it.overrideDisplayName) ? it.overrideDisplayName
        : !string.IsNullOrEmpty(it.displayName) ? it.displayName
        : it.itemName;

    /// <summary>One owned item for <paramref name="query"/>, or a problem to report (not owned, ambiguous).</summary>
    private static bool Find(CosmeticsController cc, string query, out CosmeticsController.CosmeticItem item, out string problem)
    {
        item = default;
        List<CosmeticsController.CosmeticItem> matches = Matches(cc, query, out bool exact);
        if (matches.Count == 0)
        {
            problem = "No owned cosmetic matches \"" + query + "\". Only items this account owns can be worn.";
            return false;
        }
        if (matches.Count > 1 && !exact)
        {
            var sb = new StringBuilder("Several owned items match \"" + query + "\": ");
            for (int i = 0; i < matches.Count && i < 8; i++)
                sb.Append(i == 0 ? "" : ", ").Append(Display(matches[i]));
            problem = sb.Append(". Which one?").ToString();
            return false;
        }
        item = matches[0];
        problem = "";
        return true;
    }

    /// <summary>Owned items whose name matches: an exact name first, else every word of the query found in the name.</summary>
    private static List<CosmeticsController.CosmeticItem> Matches(CosmeticsController cc, string? query, out bool exact)
    {
        exact = false;
        var all = new List<CosmeticsController.CosmeticItem>();
        foreach (CosmeticsController.CosmeticItem it in cc.unlockedCosmetics)
        {
            if (!it.isNullItem && !string.IsNullOrEmpty(it.itemName))
                all.Add(it);
        }
        if (string.IsNullOrWhiteSpace(query))
            return all;

        string q = Norm(query!);
        foreach (CosmeticsController.CosmeticItem it in all)
        {
            if (Norm(Display(it)) == q || Norm(it.itemName) == q)
            {
                exact = true;
                return new List<CosmeticsController.CosmeticItem> { it };
            }
        }
        string[] words = query!.ToUpperInvariant().Split(s_separators, StringSplitOptions.RemoveEmptyEntries);
        var found = new List<CosmeticsController.CosmeticItem>();
        foreach (CosmeticsController.CosmeticItem it in all)
        {
            string name = Norm(Display(it));
            bool every = words.Length > 0;
            foreach (string w in words)
            {
                if (name.IndexOf(Norm(w), StringComparison.Ordinal) < 0)
                {
                    every = false;
                    break;
                }
            }
            if (every)
                found.Add(it);
        }
        return found;
    }

    private static string Norm(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s.ToUpperInvariant())
        {
            if (char.IsLetterOrDigit(c))
                sb.Append(c);
        }
        return sb.ToString();
    }
}
