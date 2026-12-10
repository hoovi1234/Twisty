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
    private const float ModelLoadSeconds = 5f;
    private static readonly char[] s_separators = { ' ', '-', '_', '.' };

    /// <summary>Words that name a kind of cosmetic (upper case, no spaces; a plural S is also accepted).</summary>
    private static readonly Dictionary<CosmeticsController.CosmeticCategory, string[]> s_kindWords = new()
    {
        [CosmeticsController.CosmeticCategory.Hat] = new[] { "HAT", "HEADWEAR" },
        [CosmeticsController.CosmeticCategory.Badge] = new[] { "BADGE" },
        [CosmeticsController.CosmeticCategory.Face] = new[] { "FACE", "MASK" },
        [CosmeticsController.CosmeticCategory.Paw] = new[] { "HAND", "HELDITEM", "ITEM", "HOLDABLE" },
        [CosmeticsController.CosmeticCategory.Glasses] = new[] { "GLASSES" },
        [CosmeticsController.CosmeticCategory.Shirt] = new[] { "SHIRT" },
        [CosmeticsController.CosmeticCategory.Pants] = new[] { "PANTS" },
        [CosmeticsController.CosmeticCategory.Fur] = new[] { "FUR", "SKIN" },
        [CosmeticsController.CosmeticCategory.Back] = new[] { "BACK", "BACKPACK", "CAPE" },
        [CosmeticsController.CosmeticCategory.Chest] = new[] { "CHEST" },
        [CosmeticsController.CosmeticCategory.Arms] = new[] { "ARM" },
        [CosmeticsController.CosmeticCategory.Neck] = new[] { "NECK", "NECKLACE", "SCARF" },
        [CosmeticsController.CosmeticCategory.Hair] = new[] { "HAIR", "WIG" },
        [CosmeticsController.CosmeticCategory.FacialHair] = new[] { "BEARD", "MUSTACHE", "FACIALHAIR" },
        [CosmeticsController.CosmeticCategory.TagEffect] = new[] { "TAGEFFECT", "EFFECT" },
    };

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

    internal static IEnumerator Equip(string query, bool leftHand, Action<string> done)
    {
        CosmeticsController? cc = CosmeticsController.instance;
        if (cc == null || cc.unlockedCosmetics == null)
        {
            done("The game's cosmetics aren't loaded yet.");
            yield break;
        }
        if (!Find(cc, query, out CosmeticsController.CosmeticItem item, out string problem))
        {
            done(problem);
            yield break;
        }
        if (item.itemCategory == CosmeticsController.CosmeticCategory.Collectable)
        {
            done(Display(item) + " is a collectable, which can't be worn this way.");
            yield break;
        }
        if (IsWorn(cc, item))
        {
            done("Already wearing " + Display(item) + ".");
            yield break;
        }
        yield return Press(cc, item, leftHand);
        done(IsWorn(cc, item) ? "Equipped " + Display(item) + "." : "The game didn't equip " + Display(item) + " (it may not have loaded yet).");
    }

    /// <summary>
    /// Takes off worn cosmetics: by name, by kind ("hat", "glasses") or "everything".
    /// </summary>
    internal static IEnumerator Unequip(string query, Action<string> done)
    {
        CosmeticsController? cc = CosmeticsController.instance;
        if (cc == null || cc.currentWornSet == null)
        {
            done("The game's cosmetics aren't loaded yet.");
            yield break;
        }
        List<CosmeticsController.CosmeticItem> targets = WornTargets(cc, query, out string? problem);
        if (problem != null)
        {
            done(problem);
            yield break;
        }

        var gone = new List<string>();
        var stuck = new List<string>();
        foreach (CosmeticsController.CosmeticItem item in targets)
        {
            // Pressing a worn item again takes it off. Hand cosmetics must be pressed with the hand they are on,
            // or the game moves them to the other hand instead.
            yield return Press(cc, item, InLeftHand(cc, item));
            (IsWorn(cc, item) ? stuck : gone).Add(Display(item));
        }
        string result = gone.Count > 0 ? "Took off " + string.Join(", ", gone) + "." : "";
        if (stuck.Count > 0)
            result += " The game didn't take off " + string.Join(", ", stuck) + ".";
        done(result.Trim());
    }

    /// <summary>
    /// Presses an item the way a wardrobe button does: wait (up to the wardrobe's 5 s) for the item's model to load,
    /// then the public three-argument call, which also redraws your gorilla and tells the room. The two-argument
    /// overload only edits the saved outfit.
    /// </summary>
    private static IEnumerator Press(CosmeticsController cc, CosmeticsController.CosmeticItem item, bool leftHand)
    {
        if (item.itemCategory != CosmeticsController.CosmeticCategory.Hoverboard)
        {
            float until = Time.unscaledTime + ModelLoadSeconds;
            while (!ModelReady(item))
            {
                if (Time.unscaledTime >= until)
                    yield break;
                yield return null;
            }
        }
        cc.PressWardrobeItemButton(item, leftHand, false);
    }

    private static bool ModelReady(CosmeticsController.CosmeticItem item)
    {
        VRRig? rig = VRRig.LocalRig;
        // Asking also starts loading the model if it isn't loaded.
        return rig != null && rig.cosmeticsObjectRegistry.Cosmetic(item.itemName) != null;
    }

    private static bool InLeftHand(CosmeticsController cc, CosmeticsController.CosmeticItem item)
    {
        CosmeticsController.CosmeticItem[]? items = cc.currentWornSet?.items;
        int slot = (int)CosmeticsController.CosmeticSlots.HandLeft;
        return items != null && slot < items.Length && !items[slot].isNullItem
            && string.Equals(items[slot].itemName, item.itemName, StringComparison.Ordinal);
    }

    /// <summary>Which worn items an "unequip" request means, or a problem to report back.</summary>
    private static List<CosmeticsController.CosmeticItem> WornTargets(CosmeticsController cc, string query, out string? problem)
    {
        problem = null;
        List<CosmeticsController.CosmeticItem> worn = WornItems(cc);
        if (worn.Count == 0)
        {
            problem = "You aren't wearing any cosmetics.";
            return worn;
        }
        query = WithoutFiller(query);
        string q = Norm(query);
        if (q is "ALL" or "EVERYTHING" or "ALLCOSMETICS" or "COSMETICS" or "OUTFIT")
            return worn;

        List<CosmeticsController.CosmeticItem> byName = Match(worn, query, out bool exact);
        if (exact)
            return byName;
        // A kind word beats a partial name: "hat" means the hat, not a worn "hatchet".
        List<CosmeticsController.CosmeticItem> byKind = worn.FindAll(it => KindMatches(it.itemCategory, q));
        if (byKind.Count > 0)
            return byKind;
        if (byName.Count == 1)
            return byName;
        if (byName.Count > 1)
        {
            problem = "Several things you're wearing match \"" + query + "\": " + Names(byName) + ". Which one?";
            return byName;
        }
        problem = "You aren't wearing anything called \"" + query + "\". You're wearing: " + Names(worn) + ".";
        return byName;
    }

    private static bool KindMatches(CosmeticsController.CosmeticCategory category, string normalised)
    {
        if (!s_kindWords.TryGetValue(category, out string[] words))
            return false;
        foreach (string w in words)
        {
            if (normalised == w || normalised == w + "S")
                return true;
        }
        return false;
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
        List<CosmeticsController.CosmeticItem> worn = WornItems(cc);
        return worn.Count == 0 ? "nothing" : Names(worn);
    }

    private static List<CosmeticsController.CosmeticItem> WornItems(CosmeticsController cc)
    {
        var list = new List<CosmeticsController.CosmeticItem>();
        CosmeticsController.CosmeticItem[]? items = cc.currentWornSet?.items;
        if (items == null)
            return list;
        var seen = new HashSet<string>(StringComparer.Ordinal);   // two-handed items fill two slots
        foreach (CosmeticsController.CosmeticItem it in items)
        {
            if (!it.isNullItem && !string.IsNullOrEmpty(it.itemName) && seen.Add(it.itemName))
                list.Add(it);
        }
        return list;
    }

    private static string Names(List<CosmeticsController.CosmeticItem> items)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < items.Count && i < 8; i++)
            sb.Append(i == 0 ? "" : ", ").Append(Display(items[i]));
        if (items.Count > 8)
            sb.Append(", ...");
        return sb.ToString();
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
        query = WithoutFiller(query);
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

    /// <summary>Owned items whose name matches <paramref name="query"/> (all of them for an empty query).</summary>
    private static List<CosmeticsController.CosmeticItem> Matches(CosmeticsController cc, string? query, out bool exact)
    {
        var all = new List<CosmeticsController.CosmeticItem>();
        foreach (CosmeticsController.CosmeticItem it in cc.unlockedCosmetics)
        {
            if (!it.isNullItem && !string.IsNullOrEmpty(it.itemName))
                all.Add(it);
        }
        return Match(all, query, out exact);
    }

    /// <summary>Items from <paramref name="all"/> by name: an exact name first, else every word of the query in the name.</summary>
    private static List<CosmeticsController.CosmeticItem> Match(List<CosmeticsController.CosmeticItem> all, string? query, out bool exact)
    {
        exact = false;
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

    /// <summary>"my party hat" → "party hat". Models often pass the player's own words.</summary>
    private static string WithoutFiller(string? query)
    {
        string[] words = (query ?? "").Split(s_separators, StringSplitOptions.RemoveEmptyEntries);
        int skip = 0;
        while (skip < words.Length - 1 && words[skip].ToUpperInvariant() is "MY" or "THE" or "A" or "AN" or "ALL" or "THOSE" or "THESE")
            skip++;
        return string.Join(" ", words, skip, words.Length - skip);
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
