namespace WiiUUnityTools;

/// <summary>
/// Labels and fields in two columns, with a grid below them. Each has its place directly: with tables that size
/// themselves, so many fields take most of a second to lay out.
/// </summary>
internal sealed class FieldSheet : Panel
{
    private const int ColumnGap = 28, LabelWidth = 104, RowGap = 6, SectionGap = 14;

    private readonly List<(Control? Label, Control? Field, Control[]? Choices)>[] columns = [[], []];
    private readonly List<(Control Label, Control Field)> grid = [];
    private Control? gridTitle;
    private int gridLabelWidth;

    public FieldSheet()
    {
        Dock = DockStyle.Top;
        Margin = Padding.Empty;
        DoubleBuffered = true;
    }

    public void Section(int column, string title) => columns[column].Add((Put(Title(title)), null, null));

    public void Field(int column, string name, Control field)
    {
        if (name != "") field.AccessibleName = name;
        columns[column].Add((name == "" ? null : Put(Caption(name)), Put(field), null));
    }

    /// <summary>Checkboxes, three in a row.</summary>
    public void Choices(int column, IEnumerable<CheckBox> boxes) => columns[column].Add((null, null, boxes.Select(b => Put(b)).ToArray()));

    /// <summary>The grid's title and its fields, three in a row.</summary>
    public void Grid(string title, IEnumerable<(string Name, Control Field)> fields)
    {
        gridTitle = Put(Title(title));
        foreach (var (name, field) in fields)
        {
            field.AccessibleName = name;
            grid.Add((Put(Caption(name)), Put(field)));
        }
        gridLabelWidth = grid.Count == 0 ? 0 : grid.Max(g => g.Label.PreferredSize.Width) + 8;
    }

    /// <summary>
    /// Gives each field's name the field's tip, so that pointing at the name explains it too. Call it after the
    /// fields have their tips.
    /// </summary>
    public void ShareTips(ToolTip tips)
    {
        var named = columns.SelectMany(c => c).Where(r => r.Label is not null && r.Field is not null).Select(r => (r.Label!, r.Field!)).Concat(grid);
        foreach (var (label, field) in named)
        {
            if (tips.GetToolTip(field) is not { Length: > 0 } tip) continue;
            tips.SetToolTip(label, tip);
            label.Cursor = Cursors.Help;
        }
    }

    private static Label Title(string text) => new() { Text = text, AutoSize = true, ForeColor = MainForm.Ink, Font = TitleFont };
    private static Label Caption(string text) => new() { Text = text, AutoSize = true, ForeColor = MainForm.Muted, UseMnemonic = false };
    private static readonly Font TitleFont = new("Segoe UI Semibold", 10.5f, FontStyle.Bold);

    private Control Put(Control control)
    {
        control.Dock = DockStyle.None;
        control.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        Controls.Add(control);
        return control;
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (columns is null || Width == 0) return;      // the base's constructor does it too
        var width = Math.Max(120, (ClientSize.Width - ColumnGap) / 2);
        var most = 0;
        for (var c = 0; c < columns.Length; c++)
        {
            var (x, y) = (c * (width + ColumnGap), 0);
            foreach (var (label, field, choices) in columns[c])
            {
                if (choices is { Length: 0 }) continue;
                if (choices is not null)
                {
                    var third = width / 3;
                    for (var i = 0; i < choices.Length; i++) Place(choices[i], x + i % 3 * third, y + i / 3 * (choices[i].Height + 4), third);
                    y += (choices.Length + 2) / 3 * (choices[0].Height + 4);
                }
                else if (field is null)
                {
                    if (y > 0) y += SectionGap - RowGap;
                    Place(label!, x - 3, y, width);
                    y += label!.Height + RowGap;
                }
                else
                {
                    // Next to a field's first line.
                    if (label is not null) Place(label, x - 3, y + 4, LabelWidth);
                    Place(field, x + LabelWidth - (field is Label ? 2 : 0), y, width - LabelWidth);
                    y += field.Height + (field is CheckBox ? 4 : field is Label ? 2 : RowGap);
                }
            }
            most = Math.Max(most, y);
        }
        if (gridTitle is not null)
        {
            most += SectionGap - RowGap;
            Place(gridTitle, -3, most, ClientSize.Width);
            most += gridTitle.Height + RowGap;
            var third = ClientSize.Width / 3;
            for (var i = 0; i < grid.Count; i++)
            {
                var (label, field) = grid[i];
                var (x, y) = (i % 3 * third, most + i / 3 * (field.Height + RowGap));
                Place(label, x - 3, y + 4, gridLabelWidth);
                Place(field, x + gridLabelWidth, y, Math.Min(130, third - gridLabelWidth - 6));
            }
            if (grid.Count > 0) most += (grid.Count + 2) / 3 * (grid[0].Field.Height + RowGap);
        }
        Height = most;
    }

    // Labels and checkboxes have a size of their own.
    private static void Place(Control control, int x, int y, int width)
    {
        if (control.AutoSize && control is not TextBoxBase) control.Bounds = new Rectangle(new Point(x, y), control.PreferredSize);
        else control.SetBounds(x, y, Math.Max(20, width), 0, BoundsSpecified.Location | BoundsSpecified.Width);
    }
}
