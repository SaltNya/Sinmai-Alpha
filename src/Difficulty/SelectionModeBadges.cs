using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Monitor.MusicSelect.ChainList;
using UnityEngine;
using UnityEngine.UI;

namespace SinmaiAlpha.Difficulty;

public static partial class ExtraDifficulty
{
    private static readonly FieldInfo CounterSheet = AccessTools.Field(typeof(SpriteCounter), "spriteSheet");
    private static readonly string[] LevelCounterNames =
        { "_digitLevel", "_doubleDigitLevel", "_difficultySingle", "_difficultyDouble", "_singleLevel", "_doubleLevel" };

    internal static bool TryGetCardBinding(MusicChainCardObejct card, out int music, out int difficulty, out bool utage)
    {
        if (Cards.TryGetValue(card, out var binding))
        {
            music = binding.Id;
            difficulty = binding.Difficulty;
            utage = binding.Utage;
            return true;
        }
        music = difficulty = -1;
        utage = false;
        return false;
    }
}

public static partial class ExtraMode
{
    private sealed class CardBadges
    {
        internal readonly List<Image> Images = new();
        internal int HierarchyCount = -1;
        internal int Frame = -1, Music, Difficulty;
        internal bool Utage;
    }

    private static readonly ConditionalWeakTable<MusicChainCardObejct, CardBadges> BadgeCards = new();

    private static MusicChainCardObejct OwningCard(Image image)
    {
        var cards = image.GetComponentsInParent<MusicChainCardObejct>(true);
        return cards.Length == 0 ? null : cards[0];
    }

    private static void TrackNewCardBadge(Image image)
    {
        // Sprite setters and animation can introduce a badge after the prefab was indexed.
        var card = OwningCard(image);
        if (card != null && BadgeCards.TryGetValue(card, out var state) && !state.Images.Contains(image))
            state.Images.Add(image);
    }

    private static void IndexCard(MusicChainCardObejct card, CardBadges state)
    {
        state.Images.Clear();
        state.Frame = -1;
        foreach (var image in card.GetComponentsInChildren<Image>(true))
        {
            var sprite = image.sprite;
            if (Images.TryGetValue(image, out var lease) && lease.Applied != null && sprite == lease.Applied)
                sprite = lease.Original;
            // The nested mini card receives the same bind calls and owns its own badges.
            if (sprite != null && IconKey(sprite.name) != null && OwningCard(image) == card)
                state.Images.Add(image);
        }
    }

    private static void RefreshCardBadges(MusicChainCardObejct card)
    {
        var state = BadgeCards.GetValue(card, _ => new CardBadges());
        int hierarchyCount = card.transform.hierarchyCount;
        if (state.HierarchyCount != hierarchyCount)
        {
            // Also catches a newly attached inactive subtree whose serialized sprites were never set through Image.sprite.
            IndexCard(card, state);
            state.HierarchyCount = hierarchyCount;
        }
        if (ExtraDifficulty.TryGetCardBinding(card, out var music, out var difficulty, out var utage))
        {
            int frame = Time.frameCount;
            if (state.Frame == frame && state.Music == music && state.Difficulty == difficulty && state.Utage == utage)
                return;
            state.Frame = frame;
            state.Music = music;
            state.Difficulty = difficulty;
            state.Utage = utage;
        }
        else state.Frame = -1;

        for (int i = state.Images.Count - 1; i >= 0; i--)
        {
            var image = state.Images[i];
            if (image == null) state.Images.RemoveAt(i);
            else Apply(image);
        }
    }
}
