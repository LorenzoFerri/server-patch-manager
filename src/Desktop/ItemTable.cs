using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ServerPatch.Core;

namespace ServerPatch.Desktop;

/// <summary>Keep selections by row identity across filtering and sorting. A fresh query clears them.</summary>
internal sealed class ItemTable<T> : UserControl where T : class
{
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        RowHeadersVisible = false,
        AllowUserToResizeRows = false,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = Color.White,
        BorderStyle = BorderStyle.None,
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        GridColor = Ui.Canvas,
        EnableHeadersVisualStyles = false,
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None
    };
    private readonly List<Func<T, object>> columns = new();
    private readonly TextBox search = Ui.Entry("Filtra righe", 180);
    private readonly Label counter = Ui.Caption("");
    private readonly HashSet<T> checks = new();
    private readonly Func<T, bool> selectable;
    private T[] all = Array.Empty<T>();
    private bool loading;

    public T Current => grid.CurrentRow?.Tag as T;
    public IReadOnlyList<T> Selected => all.Where(checks.Contains).ToArray();
    public event Action SelectionChanged;
    public event Action Activated;
    public event Action ChecksChanged;

    public ItemTable(string label, Func<T, bool> selectable = null)
    {
        Dock = DockStyle.Fill;
        this.selectable = selectable;
        grid.AccessibleName = label;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(220, 230, 233);
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Ui.Ink;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(203, 236, 231);
        grid.DefaultCellStyle.SelectionForeColor = Ui.Ink;
        grid.DefaultCellStyle.Padding = new Padding(4, 0, 2, 0);
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 250, 251);
        if (selectable != null)
        {
            grid.Columns.Add(new DataGridViewCheckBoxColumn
            {
                HeaderText = "Scegli", AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells,
                MinimumWidth = 42, SortMode = DataGridViewColumnSortMode.NotSortable
            });
            grid.CurrentCellDirtyStateChanged += (_, _) =>
            {
                if (grid.CurrentCell is DataGridViewCheckBoxCell && grid.IsCurrentCellDirty)
                    grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            grid.CellValueChanged += (_, e) =>
            {
                if (loading || e.RowIndex < 0 || e.ColumnIndex != 0) return;
                var row = grid.Rows[e.RowIndex];
                if (!(row.Tag is T item)) return;
                if (true.Equals(row.Cells[0].Value)) checks.Add(item);
                else checks.Remove(item);
                UpdateCounter();
                ChecksChanged?.Invoke();
            };
        }
        else grid.ReadOnly = true;

        grid.CurrentCellChanged += (_, _) => { if (!loading) SelectionChanged?.Invoke(); };
        grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex >= 0 && (selectable == null || e.ColumnIndex > 0)) Activated?.Invoke();
        };
        grid.FontChanged += (_, _) => ResizeRows();
        grid.SortCompare += CompareVersions;
        ResizeRows();
        search.TextChanged += (_, _) => Render();
        Controls.Add(grid);
        Controls.Add(Ui.Row(Ui.Caption("Filtro"), search, counter));
    }

    private void ResizeRows()
    {
        grid.RowTemplate.Height = grid.Font.Height * 2;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersHeight = grid.Font.Height * 2 + 2;
    }

    private static void CompareVersions(object sender, DataGridViewSortCompareEventArgs e)
    {
        if (e.Column.Tag is not true) return;
        string a = Convert.ToString(e.CellValue1), b = Convert.ToString(e.CellValue2);
        bool left = Versions.Valid(a), right = Versions.Valid(b);
        e.SortResult = left && right ? Versions.Compare(a, b) : left != right
            ? left.CompareTo(right) : StringComparer.CurrentCultureIgnoreCase.Compare(a, b);
        e.Handled = true;
    }

    public ItemTable<T> Column(string title, int weight, Func<T, object> value, bool version = false)
    {
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = title, ReadOnly = true, MinimumWidth = Math.Min(150, weight),
            FillWeight = weight, SortMode = DataGridViewColumnSortMode.Automatic, Tag = version
        });
        columns.Add(value);
        return this;
    }

    public void FocusRow(Func<T, bool> match)
    {
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (!match((T)row.Tag)) continue;
            grid.CurrentCell = row.Cells[0];
            return;
        }
    }

    public T RequireRow() => Current ?? throw new InvalidOperationException("Seleziona una riga.");

    public void ClearFilter() => search.Clear();

    public void LoadRows(IEnumerable<T> items)
    {
        all = items.ToArray();
        checks.Clear();
        Render();
        ChecksChanged?.Invoke();
    }

    public void CheckVisible(Func<T, bool> include)
    {
        checks.Clear();
        foreach (DataGridViewRow row in grid.Rows)
        {
            var item = (T)row.Tag;
            if (selectable(item) && include(item)) checks.Add(item);
        }
        Render();
        ChecksChanged?.Invoke();
    }

    public void UncheckAll()
    {
        checks.Clear();
        Render();
        ChecksChanged?.Invoke();
    }

    private void Render()
    {
        loading = true;
        grid.SuspendLayout();
        try
        {
            grid.Rows.Clear();
            string filter = search.Text.Trim();
            foreach (var item in all)
            {
                var cells = columns.Select(read => read(item)).ToList();
                if (filter.Length != 0 && !cells.Any(value =>
                    Convert.ToString(value).IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0))
                    continue;
                if (selectable != null) cells.Insert(0, checks.Contains(item));
                var row = grid.Rows[grid.Rows.Add(cells.ToArray())];
                row.Tag = item;
                if (selectable != null && !selectable(item))
                {
                    row.Cells[0].ReadOnly = true;
                    row.Cells[0].Style.BackColor = Ui.Canvas;
                    row.DefaultCellStyle.ForeColor = Ui.Muted;
                }
            }
        }
        finally
        {
            grid.ResumeLayout();
            loading = false;
        }
        UpdateCounter();
        SelectionChanged?.Invoke();
    }

    private void UpdateCounter()
    {
        counter.Text = $"Righe {grid.RowCount} di {all.Length}";
        if (selectable == null) return;
        int hidden = checks.Count - grid.Rows.Cast<DataGridViewRow>().Count(r => checks.Contains((T)r.Tag));
        counter.Text += $"   /   Selezionate {checks.Count}";
        if (hidden != 0) counter.Text += $"   /   Nascoste {hidden}";
        counter.ForeColor = hidden > 0 ? Ui.Warning : Ui.Muted;
    }
}
