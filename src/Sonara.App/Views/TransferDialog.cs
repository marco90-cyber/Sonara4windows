using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Sonara.App.Ui;
using Sonara.Core.Connect;

namespace Sonara.App.Views;

/// <summary>Sceglie cosa esportare o importare: voci intere, playlist una per una, e se tenere quello che c'è già.</summary>
public static class TransferDialog
{
    public static async Task<(Selection Sel, bool Replace)?> ShowAsync(XamlRoot root, string title, string intro, SyncData data, bool askMode, string ok)
    {
        var sel = new Selection();
        var body = new StackPanel { Spacing = 4, MinWidth = 380 };
        body.Children.Add(new TextBlock { Text = intro, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var checks = new List<(CheckBox Box, Action<bool> Set)>();
        void Add(string text, Action<bool> set, UIElement parent)
        {
            var c = new CheckBox { Content = text, IsChecked = true };
            set(true);
            c.Checked += (_, _) => set(true);
            c.Unchecked += (_, _) => set(false);
            checks.Add((c, set));
            ((Panel)parent).Children.Add(c);
        }
        void Head(string text) => body.Children.Add(new TextBlock { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) });

        if (data.Favorites.Count > 0) Add($"Brani preferiti ({data.Favorites.Count})", v => sel.Favorites = v, body);
        if (data.Saved.Count > 0) Add($"Salvati: album, artisti e playlist ({data.Saved.Count})", v => sel.Saved = v, body);
        if (data.Dislikes.Count + data.Plays.Count + data.History.Count + data.Searches.Count + data.FavGenres.Count + data.FavArtists.Count > 0)
            Add("Gusti e cronologia (non mi piace, ascolti, cronologia, generi e artisti preferiti)", v => sel.Taste = v, body);
        if (data.Overrides.Count > 0) Add($"Sorgenti cambiate ({data.Overrides.Count})", v => sel.Sources = v, body);
        if (data.Playlists.Count > 0)
        {
            Head("Le tue playlist");
            foreach (var p in data.Playlists) { var id = p.Id; Add($"{p.Name} ({p.Items.Count})", v => { if (v) sel.Playlists.Add(id); else sel.Playlists.Remove(id); }, body); }
        }
        if (data.Imports.Count > 0)
        {
            Head("Playlist importate");
            foreach (var i in data.Imports) { var id = i.Entry.BrowseId; Add($"{i.Entry.Title} ({i.Tracks.Count})", v => { if (v) sel.Imports.Add(id); else sel.Imports.Remove(id); }, body); }
        }
        if (checks.Count == 0) { await K.Info(root, title, "Qui non c'è niente da scegliere."); return null; }

        var all = new CheckBox { Content = "Seleziona tutto", IsChecked = true, Margin = new Thickness(0, 0, 0, 4) };
        all.Click += (_, _) => { foreach (var (b, _) in checks) b.IsChecked = all.IsChecked; };

        var mode = new RadioButtons { SelectedIndex = 0, Margin = new Thickness(0, 4, 0, 0) };
        mode.Items.Add("Tieni quello che ho già e aggiungi");
        mode.Items.Add("Sostituisci quello che ho con questo");

        var list = new ScrollViewer { Content = body, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var root2 = new StackPanel { Spacing = 8 };
        root2.Children.Add(all);
        root2.Children.Add(list);
        if (askMode) { root2.Children.Add(new TextBlock { Text = "Con quello che hai già", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) }); root2.Children.Add(mode); }

        var d = new ContentDialog { XamlRoot = root, Title = title, Content = root2, PrimaryButtonText = ok, CloseButtonText = "Annulla", DefaultButton = ContentDialogButton.Primary };
        void Enable() => d.IsPrimaryButtonEnabled = !sel.IsEmpty;
        foreach (var (b, _) in checks) { b.Checked += (_, _) => Enable(); b.Unchecked += (_, _) => Enable(); }
        if (await d.ShowAsync() != ContentDialogResult.Primary || sel.IsEmpty) return null;
        return (sel, askMode && mode.SelectedIndex == 1);
    }
}
