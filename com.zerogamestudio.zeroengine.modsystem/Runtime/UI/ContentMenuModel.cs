using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ZeroEngine.ModSystem.UI
{
    public enum ContentPage { Dlc, Mods }
    public enum ContentTone { Neutral, Ready, Pending, Error }
    public enum ContentCommand { None, OpenStore, EnableMod, DisableMod, Refresh, CopyErrors, BrowseMods, Close }

    /// <summary>One immutable, display-only snapshot item. The host owns all access decisions.</summary>
    public sealed class ContentItem
    {
        public readonly ContentPage Page;
        public readonly string Id, Title, Subtitle, Status, Detail, Meta, ActionLabel;
        public readonly ContentTone Tone;
        public readonly ContentCommand Action;
        public readonly Texture Background, Portrait;
        public readonly IReadOnlyList<KeyValuePair<string, string>> Fields;
        public readonly bool ActionEnabled;

        public ContentItem(ContentPage page, string id, string title, string subtitle, string status, ContentTone tone,
            string detail, string meta = null, ContentCommand action = ContentCommand.None, string actionLabel = null,
            bool enabled = true, Texture background = null, Texture portrait = null,
            IEnumerable<KeyValuePair<string, string>> fields = null)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Stable content ID required.", nameof(id));
            if (page != ContentPage.Dlc && page != ContentPage.Mods) throw new ArgumentOutOfRangeException(nameof(page));
            if (action != ContentCommand.None && (page == ContentPage.Dlc
                ? action != ContentCommand.OpenStore
                : action != ContentCommand.EnableMod && action != ContentCommand.DisableMod))
                throw new ArgumentException("This action does not belong to the content type.", nameof(action));
            Page = page;
            Id = id;
            Title = Line(string.IsNullOrWhiteSpace(title) ? id : title);
            Subtitle = Line(subtitle);
            Detail = Line(detail);
            Meta = Line(meta);
            Status = Line(status);
            Tone = tone;
            Action = action;
            ActionLabel = Line(actionLabel);
            ActionEnabled = enabled && action != ContentCommand.None;
            Background = background;
            Portrait = portrait;
            var info = new List<KeyValuePair<string,string>>();
            if (fields != null)
                foreach (var pair in fields)
                {
                    if (string.IsNullOrWhiteSpace(pair.Value)) continue;
                    info.Add(new KeyValuePair<string,string>(Line(pair.Key),Line(pair.Value)));
                    if (info.Count == 4) break;
                }
            Fields = info.AsReadOnly();
        }

        private static string Line(string value)
        {
            string text = (value ?? string.Empty).Replace('\n',' ').Replace('\r',' ').Replace('\t',' ').Trim();
            return text.Length > 512 ? text.Substring(0, 509) + "..." : text;
        }
    }

    public sealed class ContentMenuText
    {
        public string Title = "Add-ons", Dlc = "DLC", Mods = "Mods";
        public string EmptyDlc = "No add-ons available", EmptyMods = "No mods found";
        public string Refresh = "Refresh", Copy = "Copy errors", Browse = "Workshop", Close = "Close";
        public string Details = "Details", Contents = "Contents";
    }

    public sealed class ContentMenuTheme
    {
        public TMP_FontAsset Font;
        public Color Background = new Color32(19, 23, 33, 255);
        public Color Surface = new Color32(34, 40, 54, 255);
        public Color Accent = new Color32(101, 170, 255, 255);
        public Color Text = new Color32(250, 250, 255, 255);
        public Color Muted = new Color32(170, 181, 200, 255);
        public Color Ready = new Color32(95, 224, 177, 255);
        public Color Pending = new Color32(255, 194, 101, 255);
        public Color Error = new Color32(255, 113, 114, 255);
        // The host can supply its own glass enclosure, motion and selection texture.
        public bool Embedded;
        public Texture SelectionWash;
        public Texture Hairline;
        public float TextScale = 1f;
    }

    public sealed class ContentSnapshot
    {
        public readonly bool HasDlc, HasMods, CanBrowse, CanCopy;
        public readonly string Notice;
        public readonly IReadOnlyList<ContentItem> Dlc, Mods;

        public ContentSnapshot(IEnumerable<ContentItem> items, bool showDlc, bool showMods,
            string notice = null, bool canBrowse = false, bool canCopy = false)
        {
            HasDlc = showDlc;
            HasMods = showMods;
            Notice = notice ?? string.Empty;
            CanBrowse = canBrowse && showMods;
            CanCopy = canCopy && showMods;
            var dlc = new List<ContentItem>();
            var mods = new List<ContentItem>();
            var seen = new HashSet<(ContentPage,string)>();
            foreach (var item in items ?? Array.Empty<ContentItem>())
            {
                if (item == null || !seen.Add((item.Page, item.Id))) continue;
                if (showDlc && item.Page == ContentPage.Dlc) dlc.Add(item);
                if (showMods && item.Page == ContentPage.Mods) mods.Add(item);
            }
            Dlc = dlc.AsReadOnly();
            Mods = mods.AsReadOnly();
        }
    }

    /// <summary>Selection survives refresh by stable ID, separately for each page.</summary>
    public sealed class ContentMenuModel
    {
        private string selectedDlc, selectedMod;
        public ContentSnapshot Snapshot { get; private set; } = new ContentSnapshot(null, false, false);
        public ContentPage Page { get; private set; }
        public IReadOnlyList<ContentItem> Rows => Page == ContentPage.Dlc ? Snapshot.Dlc : Snapshot.Mods;
        public int Index { get; private set; } = -1;
        public ContentItem Selected => Index < 0 ? null : Rows[Index];

        public void Refresh(ContentSnapshot snapshot)
        {
            Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
            if (!SelectPage(Page)) SelectPage(snapshot.HasDlc ? ContentPage.Dlc : ContentPage.Mods);
            if (!snapshot.HasDlc && !snapshot.HasMods) Index = -1;
        }

        public bool SelectPage(ContentPage page)
        {
            if (!(page == ContentPage.Dlc ? Snapshot.HasDlc : page == ContentPage.Mods && Snapshot.HasMods))
                return false;
            Page = page;
            string key = page == ContentPage.Dlc ? selectedDlc : selectedMod;
            Index = -1;
            if (Rows.Count == 0) return true;
            for (int i = 0; i < Rows.Count; i++)
                if (Rows[i].Id == key) return Select(i);
            return Select(0);
        }

        public bool Select(int index)
        {
            if (index < 0 || index >= Rows.Count) return false;
            Index = index;
            if (Page == ContentPage.Dlc) selectedDlc = Selected.Id;
            else selectedMod = Selected.Id;
            return true;
        }
    }
}
