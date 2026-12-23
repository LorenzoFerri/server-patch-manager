using System;
using System.Drawing;
using System.Windows.Forms;

namespace ServerPatch.Desktop;

/// <summary>Shared WinForms styling and layout. Controls inherit the user's DPI settings.</summary>
internal static class Ui
{
    public static string Lines(string text) => text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
    public static readonly Color Ink = Color.FromArgb(27, 44, 56);
    public static readonly Color Muted = Color.FromArgb(74, 95, 107);
    public static readonly Color Accent = Color.FromArgb(0, 103, 98);
    public static readonly Color Canvas = Color.FromArgb(241, 245, 246);
    public static readonly Color Warning = Color.FromArgb(149, 55, 31);

    public static Label Caption(string text) => new()
    {
        Text = text, AutoSize = true, UseMnemonic = false, ForeColor = Muted,
        Margin = new Padding(0, 7, 7, 4)
    };

    public static Label Heading(string text, float size = 12) => new()
    {
        AutoSize = true, Text = text, ForeColor = Ink, UseMnemonic = false,
        Margin = new Padding(0, 8, 0, 6), Font = new Font("Segoe UI", size, FontStyle.Bold)
    };

    public static Button Button(string title, Action action, bool primary = false)
    {
        var b = new Button
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlatStyle = FlatStyle.Flat,
            Text = title, AccessibleName = title, Margin = new Padding(0, 1, 7, 6),
            ForeColor = primary ? Color.White : Ink, BackColor = primary ? Accent : Color.White,
            Padding = new Padding(8, 3, 8, 3), UseVisualStyleBackColor = false
        };
        b.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(184, 200, 206);
        if (primary)
        {
            b.EnabledChanged += (_, _) => b.BackColor = b.Enabled ? Accent : Canvas;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(0, 83, 79);
            b.FlatAppearance.MouseDownBackColor = Color.FromArgb(0, 65, 61);
        }
        b.Click += (_, _) => action();
        return b;
    }

    public static CheckBox Check(string title) => new()
    {
        AutoSize = true, Text = title, Margin = new Padding(0, 4, 11, 3), UseMnemonic = false
    };

    public static TextBox Entry(string label, int width = 180) => new()
    {
        AccessibleName = label, Width = width, Margin = new Padding(0, 4, 10, 5)
    };

    public static TextBox Output(string label) => new()
    {
        AccessibleName = label, Dock = DockStyle.Fill, ReadOnly = true, Multiline = true,
        BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle, ScrollBars = ScrollBars.Vertical
    };

    public static FlowLayoutPanel Row(params Control[] items)
    {
        var row = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty, Dock = DockStyle.Top, WrapContents = true
        };
        row.Controls.AddRange(items);
        return row;
    }

    public static Panel Layout(Control content, Control top = null, Control bottom = null)
    {
        var panel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        content.Dock = DockStyle.Fill;
        panel.Controls.Add(content);
        if (bottom != null)
        {
            bottom.Dock = DockStyle.Bottom;
            panel.Controls.Add(bottom);
        }
        if (top != null)
        {
            top.Dock = DockStyle.Top;
            panel.Controls.Add(top);
        }
        return panel;
    }

    public static Panel Stack(params Control[] rows)
    {
        var content = new TableLayoutPanel
        {
            ColumnCount = 1, RowCount = rows.Length, AutoSize = true, Dock = DockStyle.Top,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < rows.Length; i++)
        {
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            content.Controls.Add(rows[i], 0, i);
        }
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        content.SizeChanged += (_, _) => scroll.AutoScrollMinSize = new Size(0, content.Height);
        scroll.Controls.Add(content);
        return scroll;
    }
}
