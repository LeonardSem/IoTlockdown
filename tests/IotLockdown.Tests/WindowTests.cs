using System.Windows.Forms;
using IotLockdown.Model;
using IotLockdown.UI;
using Xunit;

namespace IotLockdown.Tests;

/// <summary>Okna budowane są w kodzie, więc sprawdzamy przynajmniej, że każde daje się utworzyć i rozłożyć.</summary>
public class WindowTests
{
    private static void OnStaThread(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    private static void Realize(Form form)
    {
        using (form)
        {
            _ = form.Handle;
            form.PerformLayout();
            Assert.True(form.Width > 100 && form.Height > 60, $"{form.GetType().Name}: {form.Size}");

            // Ustaw IOT_SHOTS=folder, żeby zapisać zrzuty okien do przejrzenia (BlockedForm po pokazaniu włączałby audyt)
            var shots = Environment.GetEnvironmentVariable("IOT_SHOTS");
            if (string.IsNullOrEmpty(shots) || form is BlockedForm) return;
            form.Show();
            Application.DoEvents();
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(shots, $"{form.GetType().Name}-{form.Text.Replace(' ', '_')}.png"));
        }
    }

    [Fact]
    public void Every_window_can_be_created()
    {
        var cfg = new Config { Settings = { AllowPing = true } };
        cfg.Programs.Add(new ProgramRule { Name = "Brak", Path = @"C:\nie-ma\x.exe", Scope = RuleScope.Lan, Ports = "7777", Inbound = true });
        cfg.Addresses.Add(new AddressRule { Name = "PJLink", Address = "192.168.1.103", Ports = "4352" });

        OnStaThread(() =>
        {
            Realize(new MainForm(cfg));
            Realize(new ProgramRuleDialog(cfg.Programs[0].Clone(), "Edytuj program"));
            Realize(new ProgramRuleDialog(null, "Dodaj program"));
            Realize(new AddressRuleDialog(cfg.Addresses[0].Clone(), "Edytuj adres"));
            Realize(new SettingsDialog(cfg.Settings));
            Realize(new PasswordDialog(setting: true));
            Realize(new PasswordDialog(setting: false));
            Realize(new ConfirmCountdownDialog(dnsConfigured: true));
            Realize(new UpdateChoiceDialog(blockUpdates: true, firstTime: true));
            Realize(new RollbackDialog());
            Realize(new ImportDialog(new IotLockdown.Core.ImportPlan(cfg, _ => false)));
            // BlockedForm uruchamia monitor dopiero w zdarzeniu Load, którego tu nie wywołujemy
            Realize(new BlockedForm(_ => { }, _ => { }));
        });
    }
}
