using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Sonara.App.Services;
using Sonara.App.Ui;
using Sonara.Core.Connect;

namespace Sonara.App.Views;

/// <summary>Impostazioni › Sonara Connect: accensione, abbinamento del telefono, telefoni abbinati.</summary>
public sealed class ConnectSettings : UserControl
{
    private readonly AppServices _a = AppServices.I;
    private readonly StackPanel _box = new() { Spacing = 8 };

    public ConnectSettings()
    {
        var r = new StackPanel { Spacing = 8 };
        r.Children.Add(K.T("Con Sonara su Android, collegato allo stesso Wi-Fi, comandi la musica di questo PC, la passi da un dispositivo all'altro e trasferisci libreria, playlist e gusti. Sonara deve essere aperta qui.", 12, Pal.Sub, false, 0));
        r.Children.Add(K.Tgl(_a.Settings.ConnectEnabled, Switch, "Consenti controllo dal telefono"));
        r.Children.Add(_box);
        Content = r;
        void Changed() => _a.RunUi(Fill);
        Loaded += (_, _) => { _a.Connect.PhonesChanged += Changed; Fill(); };
        Unloaded += (_, _) => _a.Connect.PhonesChanged -= Changed;
        Fill();
    }

    private void Switch(bool on)
    {
        _a.Settings.ConnectEnabled = on;
        _a.Settings.Save();
        if (!on) _a.Connect.Stop();
        else if (_a.StartConnect() is string error) _ = K.Info(XamlRoot, "Sonara Connect non parte", error);
        Fill();
    }

    private void Fill()
    {
        _box.Children.Clear();
        var c = _a.Connect;
        if (c.Running)
        {
            var addresses = ConnectServer.LocalAddresses();
            var where = addresses.Count == 0 ? "nessuna rete trovata" : string.Join(", ", addresses.Select(x => c.Port == ConnectServer.DefaultPort ? x : $"{x}:{c.Port}"));
            _box.Children.Add(K.T($"Acceso · questo PC è «{c.PcName}», indirizzo {where}", 12, Pal.Text, false, 0));
            _box.Children.Add(K.T("La prima volta Windows può chiedere il permesso del firewall: consenti l'accesso sulle reti private." +
                                  (c.Discoverable ? "" : " La ricerca automatica non è disponibile: sul telefono scrivi l'indirizzo a mano."), 12, Pal.Sub, false, 0));
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(K.Pill("Abbina telefono", ShowCode, true, K.Add));
            _box.Children.Add(row);
        }
        if (c.Phones.Count == 0) return;
        _box.Children.Add(K.T("Telefoni abbinati", 13, Pal.Text, true));
        foreach (var phone in c.Phones)
        {
            var p = phone;
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            var name = K.T($"{p.Name} · dal {DateTimeOffset.FromUnixTimeMilliseconds(p.PairedAt).LocalDateTime:d}", 13, Pal.Text);
            name.VerticalAlignment = VerticalAlignment.Center;
            line.Children.Add(name);
            line.Children.Add(K.Pill("Rimuovi", async () =>
            {
                if (await K.Confirm(XamlRoot, $"Rimuovere «{p.Name}»?", "Per ricollegarlo servirà un nuovo codice.", "Rimuovi")) c.Remove(p.Id);
            }, false, null, 32));
            _box.Children.Add(line);
        }
    }

    private async void ShowCode()
    {
        var c = _a.Connect;
        var code = c.NewCode();
        var body = new StackPanel { Spacing = 12, MinWidth = 320 };
        body.Children.Add(K.T("Sul telefono apri Sonara, tocca «Dispositivi» in alto nella Home, scegli questo PC e scrivi:", 13, Pal.Text, false, 0));
        var big = K.T($"{code[..3]} {code[3..]}", 44, Pal.Accent, true);
        big.HorizontalAlignment = HorizontalAlignment.Center;
        body.Children.Add(big);
        body.Children.Add(K.T("Il codice vale 5 minuti. La finestra si chiude da sola ad abbinamento fatto.", 12, Pal.Sub, false, 0));
        var d = new ContentDialog { XamlRoot = XamlRoot, Title = "Abbina telefono", Content = body, CloseButtonText = "Annulla" };
        void Done() => _a.RunUi(d.Hide);
        c.PhonesChanged += Done;
        try { await d.ShowAsync(); }
        finally { c.PhonesChanged -= Done; c.CancelCode(); }
    }
}
