using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class HotkeyWindow : NativeWindow, IDisposable
{
    public const Keys DefaultArea = Keys.Control | Keys.Shift | Keys.F9;
    public const Keys DefaultFull = Keys.Control | Keys.Shift | Keys.F10;
    public const Keys DefaultRepeat = Keys.Control | Keys.Shift | Keys.F11;
    internal Action LocalStop;
    private const int HotkeyMessage = 0x0312;
    private readonly Dictionary<Keys, int> registrations = new Dictionary<Keys, int>();
    private readonly Action<Keys> pressed;

    public Keys Area { get; private set; }
    public Keys Full { get; private set; }
    public Keys Repeat { get; private set; }
    public bool AreaRegistered { get { return registrations.ContainsKey(Area); } }
    public bool FullRegistered { get { return registrations.ContainsKey(Full); } }
    public bool RepeatRegistered { get { return registrations.ContainsKey(Repeat); } }

    public HotkeyWindow(Keys area, Keys full, Keys repeat, Action<Keys> pressed)
    {
        Area = area;
        Full = full;
        Repeat = repeat;
        this.pressed = pressed;
        CreateHandle(new CreateParams { Caption = "EasyScreenHotkeys", Parent = new IntPtr(-3) });
        Register(area);
        Register(full);
        Register(repeat);
    }

    public bool TryApply(Keys area, Keys full, Keys repeat, Action save, out Keys unavailable)
    {
        var requested = new[] { area, full, repeat };
        var added = new List<Keys>();
        bool committed = false;
        unavailable = Keys.None;
        try
        {
            foreach (Keys key in requested)
            {
                if (registrations.ContainsKey(key))
                    continue;

                if (!Register(key))
                {
                    unavailable = key;
                    return false;
                }

                added.Add(key);
            }

            save();
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                foreach (Keys key in added)
                    Unregister(key);
            }
        }

        foreach (Keys key in registrations.Keys.Except(requested).ToArray())
            Unregister(key);
        Area = area;
        Full = full;
        Repeat = repeat;
        return true;
    }

    public static bool IsValid(Keys shortcut)
    {
        Keys key = shortcut & Keys.KeyCode;
        Keys modifiers = shortcut & Keys.Modifiers;
        if ((modifiers & ~(Keys.Control | Keys.Alt | Keys.Shift)) != 0 ||
            key == Keys.None || key == Keys.ShiftKey || key == Keys.ControlKey ||
            key == Keys.Menu || key == Keys.LWin || key == Keys.RWin ||
            (key >= Keys.LShiftKey && key <= Keys.RMenu))
            return false;

        return modifiers != Keys.None || (key >= Keys.F1 && key <= Keys.F24) ||
            key == Keys.PrintScreen || key == Keys.Pause || key == Keys.Scroll ||
            key == Keys.Insert || key == Keys.End || key == Keys.Home ||
            key == Keys.PageUp || key == Keys.PageDown;
    }

    public static void ReadShortcuts(string[] lines, out Keys area, out Keys full, out Keys repeat)
    {
        area = DefaultArea;
        full = DefaultFull;
        int first, second, third;
        if (lines.Length >= 2 && int.TryParse(lines[0], out first) && int.TryParse(lines[1], out second) &&
            first != second && IsValid((Keys)first) && IsValid((Keys)second))
        {
            area = (Keys)first;
            full = (Keys)second;
        }

        Keys[] occupied = { area, full };
        repeat = lines.Length >= 3 && int.TryParse(lines[2], out third) &&
            (Keys)third != area && (Keys)third != full && IsValid((Keys)third)
            ? (Keys)third
            : new[] { DefaultRepeat, Keys.Control | Keys.Shift | Keys.F8, Keys.Control | Keys.Shift | Keys.F7 }
                .First(key => !occupied.Contains(key));
    }

    public static string Describe(Keys shortcut)
    {
        var parts = new List<string>();
        if ((shortcut & Keys.Control) != 0) parts.Add("Ctrl");
        if ((shortcut & Keys.Shift) != 0) parts.Add("Shift");
        if ((shortcut & Keys.Alt) != 0) parts.Add("Alt");
        Keys key = shortcut & Keys.KeyCode;
        if (key >= Keys.D0 && key <= Keys.D9)
            parts.Add(((int)(key - Keys.D0)).ToString());
        else
            parts.Add(new KeysConverter().ConvertToInvariantString(key));

        return string.Join("+", parts);
    }

    private bool Register(Keys shortcut)
    {
        // Up to three current and three pending bindings coexist during a change.
        int id = Enumerable.Range(1, 6).First(candidate => !registrations.ContainsValue(candidate));
        uint modifiers = 0x4000;
        if ((shortcut & Keys.Control) != 0) modifiers |= 0x0002;
        if ((shortcut & Keys.Shift) != 0) modifiers |= 0x0004;
        if ((shortcut & Keys.Alt) != 0) modifiers |= 0x0001;
        if (!RegisterHotKey(Handle, id, modifiers, (uint)(shortcut & Keys.KeyCode)))
            return false;

        registrations.Add(shortcut, id);
        return true;
    }

    private void Unregister(Keys shortcut)
    {
        UnregisterHotKey(Handle, registrations[shortcut]);
        registrations.Remove(shortcut);
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x8051 && LocalStop != null)
        {
            LocalStop();
            return;
        }
        if (message.Msg == HotkeyMessage)
        {
            int id = message.WParam.ToInt32();
            uint input = unchecked((uint)message.LParam.ToInt64());
            Keys key = (Keys)(input >> 16);
            if ((input & 1) != 0) key |= Keys.Alt;
            if ((input & 2) != 0) key |= Keys.Control;
            if ((input & 4) != 0) key |= Keys.Shift;
            int registeredId;
            if (registrations.TryGetValue(key, out registeredId) && registeredId == id)
                pressed(key);
            return;
        }

        base.WndProc(ref message);
    }

    public void Dispose()
    {
        foreach (Keys key in registrations.Keys.ToArray())
            Unregister(key);
        DestroyHandle();
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}

internal sealed class HotkeySettings : Form
{
    private readonly ShortcutField area;
    private readonly ShortcutField full;
    private readonly ShortcutField repeat;
    private readonly Label error;

    public HotkeySettings(Keys areaShortcut, Keys fullShortcut, Keys repeatShortcut, Func<Keys, Keys, Keys, string> apply)
    {
        Text = Brand.Name + " — горячие клавиши";
        Font = SystemFonts.MessageBoxFont;
        AutoScaleMode = AutoScaleMode.Font;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        TopMost = true;
        ClientSize = new Size(480, 238);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, RowCount = 6
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        foreach (int height in new[] { 40, 30, 30, 30, 34, 40 })
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        Controls.Add(layout);

        var hint = new Label
        {
            Dock = DockStyle.Fill,
            Text = "Щёлкни по полю и нажми сочетание или отдельную клавишу, например End или F9."
        };
        layout.Controls.Add(hint, 0, 0);
        layout.SetColumnSpan(hint, 2);
        error = new Label { Dock = DockStyle.Fill, ForeColor = Color.Firebrick };
        area = AddField(layout, "Выделить область", areaShortcut, 1);
        full = AddField(layout, "Снять весь экран", fullShortcut, 2);
        repeat = AddField(layout, "Повторить область", repeatShortcut, 3);
        layout.Controls.Add(error, 0, 4);
        layout.SetColumnSpan(error, 2);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel, AutoSize = true };
        var save = new Button { Text = "Сохранить", AutoSize = true };
        save.Click += delegate
        {
            error.Text = apply(area.Shortcut, full.Shortcut, repeat.Shortcut) ?? "";
            if (error.Text.Length == 0)
                DialogResult = DialogResult.OK;
        };
        var reset = new Button { Text = "По умолчанию", AutoSize = true };
        reset.Click += delegate
        {
            area.SetShortcut(HotkeyWindow.DefaultArea);
            full.SetShortcut(HotkeyWindow.DefaultFull);
            repeat.SetShortcut(HotkeyWindow.DefaultRepeat);
        };
        buttons.Controls.AddRange(new Control[] { save, cancel, reset });
        layout.Controls.Add(buttons, 0, 5);
        layout.SetColumnSpan(buttons, 2);
        CancelButton = cancel;
        AcceptButton = save;
        EventHandler validate = delegate
        {
            bool duplicate = area.Shortcut == full.Shortcut || area.Shortcut == repeat.Shortcut ||
                full.Shortcut == repeat.Shortcut;
            save.Enabled = !duplicate;
            error.Text = duplicate ? "Для каждого действия нужно отдельное сочетание клавиш." : "";
        };
        area.ShortcutChanged += validate;
        full.ShortcutChanged += validate;
        repeat.ShortcutChanged += validate;
        validate(this, EventArgs.Empty);
        Prefs.Apply(this);
    }

    public void RecordRegisteredShortcut(Keys shortcut)
    {
        if (area.Focused)
            area.SetShortcut(shortcut);
        else if (full.Focused)
            full.SetShortcut(shortcut);
        else if (repeat.Focused)
            repeat.SetShortcut(shortcut);
    }

    private ShortcutField AddField(TableLayoutPanel layout, string label, Keys shortcut, int row)
    {
        layout.Controls.Add(new Label
        {
            Text = label, TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill
        }, 0, row);
        var field = new ShortcutField
        {
            ReadOnly = true, Dock = DockStyle.Top, ShortcutsEnabled = false, AccessibleName = label
        };
        field.ShortcutChanged += delegate { error.Text = ""; };
        field.SetShortcut(shortcut);
        layout.Controls.Add(field, 1, row);
        return field;
    }

    private sealed class ShortcutField : TextBox
    {
        public event EventHandler ShortcutChanged;
        public Keys Shortcut { get; private set; }

        public void SetShortcut(Keys shortcut)
        {
            Shortcut = shortcut;
            Text = HotkeyWindow.Describe(shortcut);
            if (ShortcutChanged != null)
                ShortcutChanged(this, EventArgs.Empty);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keys)
        {
            if ((keys & Keys.KeyCode) == Keys.Tab || keys == Keys.Escape || keys == Keys.Enter)
                return base.ProcessCmdKey(ref message, keys);

            if (HotkeyWindow.IsValid(keys))
                SetShortcut(keys);

            return true;
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.PrintScreen)
                SetShortcut(e.KeyData);
            base.OnKeyUp(e);
        }
    }
}
