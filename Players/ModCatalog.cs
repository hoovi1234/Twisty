using System;
using System.Collections.Generic;

namespace Twisty.Players;

/// <summary>
/// Photon player-property keys that known mods set to announce themselves, with the mod's name. Collected from the
/// mod-checker lists that public mod menus ship (Pixelyth and Seralyth, both forks of the same menu, and ii Reborn), so it names
/// the usual suspects; a key alone is spoofable and proves nothing. Matched case-insensitively.
/// </summary>
internal static class ModCatalog
{
    /// <summary>Key → mod name.</summary>
    private static readonly Dictionary<string, string> s_names = new(StringComparer.OrdinalIgnoreCase)
    {
        // Cheat menus (also listed in s_cheatMenus).
        { "genesis", "Genesis" },
        { "void", "Void" },
        { "void_menu_open", "Void" },
        { "6p72ly3j85pau2g9mda6ib8px", "CCM V2" },
        { "6XpyykmrCthKhFeUfkYGxv7xnXpoe2", "CCM V2" },
        { "cronos", "Cronos" },
        { "ORBIT", "Orbit" },
        { "ØƦƁƖƬ", "Orbit" },
        { "Violet On Top", "Violet" },
        { "violetpaiduser", "Violet" },
        { "violetfree", "Violet" },
        { "obsidianmc", "Obsidian" },
        { "dark", "Shiba GT Dark" },
        { "hidden menu", "Hidden" },
        { "oblivionuser", "Oblivion" },
        { "eyerock reborn", "Eye Rock" },
        { "asteroidlite", "Asteroid Lite" },
        { "y u lookin in here weirdo", "Malachi Reborn" },
        { "hgrehngio889584739_hugb", "Resurgence" },
        { "hgrehngio889584739_hugb\n", "Resurgence" },
        { "iiAdminCosmetic", "ii Reborn" },   // its fake staff cosmetics, shared with other ii users

        // Other mods (mostly harmless: watches, phones, cosmetics, body tracking...).
        { "HP_Left", "Holdable Pad" },
        { "GrateVersion", "Grate" },
        { "BANANAOS", "Banana OS" },
        { "GC", "Gorilla Craft" },
        { "CarName", "Gorilla Vehicles" },
        { "FPS-Nametags for Zlothy", "FPS Tags" },
        { "MP25", "Monke Phone" },
        { "monkephone", "Monke Phone" },
        { "GorillaWatch", "Gorilla Watch" },
        { "InfoWatch", "Info Watch" },
        { "BananaPhone", "Banana Phone" },
        { "Vivid", "Vivid" },
        { "RGBA", "Custom Cosmetics" },
        { "colour", "Custom Cosmetics" },
        { "CustomMaterial", "Custom Cosmetics" },
        { "cheese is gouda", "WhosIsCheating" },
        { "shirtversion", "Gorilla Shirts" },
        { "GorillaShirts", "Gorilla Shirts" },
        { "ShirtProperties", "Gorilla Shirts" },
        { "GS", "Gorilla Shirts" },
        { "gpronouns", "Gorilla Pronouns" },
        { "gfaces", "Gorilla Faces" },
        { "pmversion", "Player Models" },
        { "gtrials", "Gorilla Trials" },
        { "msp", "Monke Smartphone" },
        { "gorillastats", "Gorilla Stats" },
        { "using gorilladrift", "Gorilla Drift" },
        { "monkehavocversion", "Monke Havoc" },
        { "tictactoe", "Tic Tac Toe" },
        { "ccolor", "Index" },
        { "imposter", "Gorilla Among Us" },
        { "spectapeversion", "Spec Tape" },
        { "cats", "Cats" },
        { "made by biotest05 :3", "Dogs" },
        { "fys cool magic mod", "Fys Magic" },
        { "chainedtogether", "Chained Together" },
        { "ChainedTogetherActive", "Chained Together" },
        { "goofywalkversion", "Goofy Walk" },
        { "elux", "Elux" },
        { "cokecosmetics", "Coke Cosmetics" },
        { "github.com/maroon-shadow/SimpleBoards", "Simple Boards" },
        { "github.com/ZlothY29IQ/GorillaMediaDisplay", "Media Display" },
        { "github.com/ZlothY29IQ/TooMuchInfo", "Too Much Info" },
        { "github.com/ZlothY29IQ/RoomUtils-IW", "Room Utils" },
        { "github.com/ZlothY29IQ/MonkeClick", "Monke Click" },
        { "github.com/ZlothY29IQ/MonkeClick-CI", "Monke Click" },
        { "github.com/ZlothY29IQ/MonkeRealism", "Monke Realism" },
        { "github.com/ZlothY29IQ/Zloth-RecRoomRig", "Rec Room Rig" },
        { "I like cheese", "Rec Room Rig" },
        { "MediaPad", "Media Pad" },
        { "GorillaCinema", "Gorilla Cinema" },
        { "CSVersion", "Custom Skin" },
        { "Body Tracking", "Body Tracking" },
        { "Body Estimation", "Body Estimation" },
        { "Gorilla Track", "Body Tracking" },
        { "EmoteWheel", "Emote Wheel" },
        { "untitled", "Untitled" },
        { "BoyDoILoveInformation Public", "BoyDoILoveInfo" },
        { "DTAOI", "DTAOI" },
        { "GorillaShop", "Gorilla Shop" },
        { "Fusioned", "Fusioned" },
        { "Atlas", "Atlas" },
        { "silliness", "Silliness" },
        { "LegsNotArms", "Legs Not Arms" },   // ZlothY's mod, also built into the hamburbur menu
    };

    /// <summary>Keys that only cheat menus set.</summary>
    private static readonly HashSet<string> s_cheatMenus = new(StringComparer.OrdinalIgnoreCase)
    {
        "genesis", "void", "void_menu_open", "6p72ly3j85pau2g9mda6ib8px", "6XpyykmrCthKhFeUfkYGxv7xnXpoe2", "cronos",
        "ORBIT", "ØƦƁƖƬ", "Violet On Top", "violetpaiduser", "violetfree", "obsidianmc", "dark",
        "hidden menu", "oblivionuser", "eyerock reborn", "asteroidlite", "y u lookin in here weirdo",
        "hgrehngio889584739_hugb", "hgrehngio889584739_hugb\n", "iiAdminCosmetic",
    };

    /// <summary>
    /// This many catalogued mods at once is not a real setup: it is a menu's "break mod checkers" or mod spoofer, which
    /// sets every key on the list.
    /// </summary>
    internal const int SpoofThreshold = 8;

    /// <summary>The name <see cref="HasFakeRankSet"/> stands for.</summary>
    internal const string FakeRankMenu = "ME Universal (Quest)";

    private static readonly string[] s_fakeRankKeys = { "level", "permissions", "privilege", "rank", "role" };

    /// <summary>
    /// The Quest menu ME Universal gives its player a fake admin rank with a fixed set of properties. Any one of these
    /// keys could be some other mod's; all five together are that menu's (turning it off leaves them behind, zeroed).
    /// </summary>
    internal static bool HasFakeRankSet(List<string> keys)
    {
        foreach (string key in s_fakeRankKeys)
        {
            if (!keys.Contains(key))
                return false;
        }
        return true;
    }

    internal static bool TryName(string key, out string name) => s_names.TryGetValue(key, out name!);

    internal static bool IsCheatMenu(string key) => s_cheatMenus.Contains(key);
}
