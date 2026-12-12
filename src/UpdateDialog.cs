using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class UpdateDialog : Form
{
    private readonly UpdateInstallation installation;
    private readonly Version current = typeof(UpdateDialog).Assembly.GetName().Version;
    private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
    private readonly Label versions = new Label { AutoSize = true };
    private readonly Label status = new Label { AutoSize = true, MaximumSize = new Size(420, 0) };
    private readonly ProgressBar progress = new ProgressBar { Dock = DockStyle.Top, Visible = false };
    private readonly Button install = new Button { AutoSize = true, Text = "Скачать и установить", Enabled = false };
    private readonly Button close = new Button { AutoSize = true, Text = "Отмена" };
    private readonly LinkLabel releasePage = new LinkLabel { AutoSize = true, Text = "Открыть релиз на GitHub", Visible = false };
    private UpdateOffer offer;
    private bool busy;
    private bool installing;
    private bool downloading;
    private bool cancellationRequested;

    internal UpdateDialog(UpdateInstallation installation, Icon icon)
    {
        this.installation = installation;
        Text = "Обновление EZ SnipDesk";
        Icon = icon;
        AutoScaleMode = AutoScaleMode.Font;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        buttons.Controls.Add(close);
        buttons.Controls.Add(install);
        var layout = new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1,
            Dock = DockStyle.Fill, Padding = new Padding(12), MinimumSize = new Size(430, 0)
        };
        layout.Controls.Add(versions);
        layout.Controls.Add(status);
        layout.Controls.Add(progress);
        layout.Controls.Add(releasePage);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        Prefs.Apply(this);

        versions.Text = "Текущая версия " + FormatVersion(current);
        close.Click += delegate { Close(); };
        AcceptButton = install;
        CancelButton = close;
        install.Click += async delegate { await DownloadAndInstallAsync(); };
        releasePage.LinkClicked += delegate
        {
            Uri page = offer == null ? GitHubReleases.LatestPage : offer.Release.Page;
            try { using (Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true })) { } }
            catch (Win32Exception) { status.Text = "Не удалось открыть страницу релиза."; }
        };
        Shown += async delegate { await CheckAsync(); };
    }

    private async Task CheckAsync()
    {
        busy = true;
        status.Text = "Проверяю последний релиз на GitHub…";
        try
        {
            offer = await GitHubUpdatePackages.CheckAsync(cancellation.Token);
            if (offer.Release.Version <= current)
            {
                status.Text = "У тебя уже актуальная версия.";
                return;
            }

            versions.Text += "    Новая версия " + offer.Release.Name;
            releasePage.Visible = true;
            install.Enabled = offer.Package != null && installation != null && UpdateInstallation.CanInstall;
            status.Text = offer.Package == null
                ? "У релиза нет подходящего EXE с размером и SHA-256. Доступно ручное скачивание."
                : installation == null
                    ? "Для встроенного обновления используй оригинальное имя EXE из релиза."
                    : !UpdateInstallation.CanInstall
                        ? "Для обновления запусти приложение без прав администратора."
                        : "После загрузки приложение перезапустится.";
        }
        catch (Exception error)
        {
            if (!IsExpected(error))
                throw;
            var deferred = error as GitHubCheckDeferredException;
            if (deferred != null)
            {
                string reason = deferred.RateLimited ? "GitHub ограничил число запросов." : "GitHub отклонил запрос.";
                status.Text = reason + " Повтори проверку после " + deferred.RetryAt.ToLocalTime().ToString("g") +
                    " или открой релиз на GitHub.";
            }
            else if (error is OperationCanceledException && !cancellationRequested)
            {
                status.Text = "GitHub не ответил вовремя. Повтори проверку или открой релиз на GitHub.";
            }
            else
            {
                status.Text = "Не удалось проверить обновления. Открой релиз на GitHub или попробуй позже.";
            }
            releasePage.Visible = true;
        }
        finally
        {
            EndOperation();
        }
    }

    private async Task DownloadAndInstallAsync()
    {
        busy = true;
        downloading = true;
        install.Enabled = false;
        close.Text = "Отмена";
        progress.Value = 0;
        progress.Visible = true;
        status.Text = "Скачиваю новый EXE…";
        string temporary = Path.Combine(Path.GetTempPath(), "ez-snipdesk-" + Guid.NewGuid().ToString("N") + ".download");
        bool created = false;
        try
        {
            var reporter = new Progress<int>(value => { if (downloading) progress.Value = value; });
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                created = true;
                await GitHubUpdatePackages.DownloadAsync(offer.Package, stream, reporter, cancellation.Token);
            }
            downloading = false;
            progress.Value = 100;
            status.Text = "Проверяю размер, SHA-256 и версию…";
            await Task.Run(() => offer.Package.Verify(temporary), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();

            installing = true;
            close.Enabled = false;
            status.Text = "Готовлю замену EXE и перезапуск…";
            await installation.InstallAsync(offer.Package, temporary);
            installing = false;
            busy = false;
            DialogResult = DialogResult.OK;
        }
        catch (Exception error)
        {
            if (!IsExpected(error))
                throw;
            if (error is InvalidDataException)
                status.Text = error.Message;
            else if (downloading)
                status.Text = "Не удалось скачать обновление. Повтори загрузку или открой релиз на GitHub.";
            else
                status.Text = "Не удалось установить обновление. Проверь доступ на запись в папку программы.";
            install.Enabled = !cancellationRequested;
        }
        finally
        {
            downloading = false;
            installing = false;
            if (created)
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (DialogResult != DialogResult.OK)
                progress.Visible = false;
            EndOperation();
        }
    }

    private void EndOperation()
    {
        busy = false;
        close.Enabled = true;
        close.Text = "Закрыть";
        if (cancellationRequested)
            Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (busy)
        {
            e.Cancel = true;
            DialogResult = DialogResult.None;
            if (!installing)
            {
                cancellationRequested = true;
                close.Enabled = false;
                cancellation.Cancel();
            }
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            cancellation.Dispose();
        base.Dispose(disposing);
    }

    private static bool IsExpected(Exception error)
    {
        return UpdateInstallation.IsOperationError(error) || error is HttpRequestException ||
            error is SerializationException || error is OperationCanceledException;
    }

    private static string FormatVersion(Version version)
    {
        return version.ToString(version.Revision != 0 ? 4 : version.Build != 0 ? 3 : 2);
    }
}
