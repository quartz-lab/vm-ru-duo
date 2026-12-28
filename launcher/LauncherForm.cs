using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Duo;

internal sealed class LauncherForm : Form
{
    private static readonly Color Ink = Color.FromArgb(242, 235, 219);
    private static readonly Color Muted = Color.FromArgb(187, 190, 177);
    private static readonly Color Gold = Color.FromArgb(228, 185, 112);
    private readonly System.Windows.Forms.Timer animation = new() { Interval = 35 };
    private readonly Bitmap backdrop;
    private readonly Font titleFont = new("Georgia", 43, FontStyle.Bold);
    private readonly Font bannerFont = new("Segoe UI", 10, FontStyle.Bold);
    private readonly Font bodyFont = new("Segoe UI", 11);
    private readonly Font buttonFont = new("Segoe UI", 15, FontStyle.Bold);
    private readonly Button play = new();
    private readonly Label status = new();
    private readonly CancellationTokenSource cancellation = new();
    private bool busy;
    private int? progress = 0;
    private int phase;

    internal LauncherForm(bool resume)
    {
        using (var stream = Asset("shore.jpg"))
        using (var image = Image.FromStream(stream))
            backdrop = new Bitmap(image);
        using (var stream = Asset("duo.ico")) Icon = new Icon(stream);

        Text = "VM-RU Duo";
        ClientSize = new Size(920, 516);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        BackColor = Color.FromArgb(13, 22, 23);
        DoubleBuffered = true;

        var banner = Label("V A L H E I M", bannerFont, Gold, new Point(64, 109));
        banner.AccessibleName = "Valheim";
        var title = Label("VM-RU Duo", titleFont, Ink, new Point(56, 134));
        var description = Label("Модифицированная сборка для совместной игры", bodyFont, Muted, new Point(65, 216));
        Controls.AddRange([banner, title, description]);

        play.Text = "Играть";
        play.Font = buttonFont;
        play.ForeColor = Color.FromArgb(29, 24, 16);
        play.BackColor = Gold;
        play.Cursor = Cursors.Hand;
        play.FlatStyle = FlatStyle.Flat;
        play.UseVisualStyleBackColor = false;
        play.FlatAppearance.BorderColor = Color.FromArgb(245, 208, 146);
        play.FlatAppearance.MouseOverBackColor = Color.FromArgb(242, 204, 139);
        play.FlatAppearance.MouseDownBackColor = Color.FromArgb(204, 160, 92);
        play.Location = new Point(65, 282);
        play.Size = new Size(278, 60);
        play.Click += async (_, _) => await RunAsync();
        Controls.Add(play);
        AcceptButton = play;

        status.Text = "Готов к запуску";
        status.ForeColor = Muted;
        status.BackColor = Color.Transparent;
        status.Font = bodyFont;
        status.Location = new Point(64, 377);
        status.Size = new Size(578, 83);
        status.AccessibleName = "Статус";
        Controls.Add(status);

        animation.Tick += (_, _) =>
        {
            phase += 5;
            if (progress is null) Invalidate();
        };
        if (resume) Shown += async (_, _) => await RunAsync();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var enabled = 1;
        DwmSetWindowAttribute(Handle, 20, ref enabled, sizeof(int));
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.DrawImage(backdrop, ClientRectangle);
        using var shade = new LinearGradientBrush(ClientRectangle, Color.FromArgb(147, 6, 12, 14),
            Color.FromArgb(6, 9, 15, 16), LinearGradientMode.Horizontal);
        e.Graphics.FillRectangle(shade, ClientRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var y = play.Bottom + Scale(22);
        var track = new Rectangle(play.Left, y, play.Width, Scale(3));
        using var rail = new SolidBrush(Color.FromArgb(130, 170, 155, 124));
        using var fill = new SolidBrush(Gold);
        e.Graphics.FillRectangle(rail, track);
        if (progress is int value)
        {
            e.Graphics.FillRectangle(fill, track.X, track.Y, track.Width * value / 100, track.Height);
        }
        else
        {
            var segment = track.Width / 4;
            var extent = track.Width - segment;
            var offset = phase % (extent * 2);
            if (offset > extent) offset = extent * 2 - offset;
            e.Graphics.FillRectangle(fill, track.X + offset, track.Y, segment, track.Height);
        }
        using var border = new Pen(Color.FromArgb(85, 201, 168, 109));
        e.Graphics.DrawRectangle(border, new Rectangle(Scale(18), Scale(18),
            ClientSize.Width - Scale(37), ClientSize.Height - Scale(37)));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        cancellation.Cancel();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            animation.Dispose();
            backdrop.Dispose();
            titleFont.Dispose();
            bannerFont.Dispose();
            bodyFont.Dispose();
            buttonFont.Dispose();
        }
        base.Dispose(disposing);
    }

    private async Task RunAsync()
    {
        if (busy) return;
        busy = true;
        play.Enabled = false;
        animation.Start();
        SetStatus("Подготавливаем запуск…", null);
        try
        {
            await Task.Run(() => Play.RunAsync(FromWorker, null, cancellation.Token), cancellation.Token);
            if (!IsDisposed) Close();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Diagnostics.Write(ex.ToString());
            if (IsDisposed) return;
            SetStatus(ex switch
            {
                HttpRequestException => "Не удалось загрузить сборку. Проверьте подключение и повторите запуск.",
                UnauthorizedAccessException => "Нет доступа к файлам игры или Gale. Проверьте права на папки.",
                IOException => ex.Message,
                _ => "Запуск не завершён. Подробности в журнале VM-RU Duo."
            }, 0);
            status.ForeColor = Color.FromArgb(242, 187, 137);
        }
        finally
        {
            if (!IsDisposed)
            {
                animation.Stop();
                play.Enabled = true;
                busy = false;
            }
        }
    }

    private void FromWorker(string message, int? value)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => SetStatus(message, value)); }
        catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
    }

    private void SetStatus(string message, int? value)
    {
        status.ForeColor = Muted;
        status.Text = message;
        progress = value;
        Invalidate();
    }

    private int Scale(int value) => (int)Math.Round(value * (DeviceDpi / 96.0));

    private static Label Label(string text, Font font, Color color, Point point) => new()
    {
        Text = text, AutoSize = true, Font = font, ForeColor = color,
        BackColor = Color.Transparent, Location = point
    };

    private static Stream Asset(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int enabled, int size);
}
