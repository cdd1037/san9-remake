using System.Text.Json;
using Godot;

namespace San9.Client.Godot;

/// <summary>Local navigation and diagnostics. Only the owning page can apply or discard text.</summary>
internal partial class EditorJsonField : CodeEdit
{
    private LineEdit _query = null!;
    private Label _location = null!;
    private int _errorLine = -1;

    public static EditorJsonField Add(Node page, string name, string text)
    {
        var bar = new HBoxContainer();
        page.AddChild(bar);
        var syntax = new CodeHighlighter { NumberColor = new("ffcf87"), SymbolColor = new("bac8df") };
        syntax.AddColorRegion("\"", "\"", new("94d7c3"));
        foreach (string word in new[] { "true", "false", "null" }) syntax.AddKeywordColor(word, new("bfafff"));
        var field = new EditorJsonField
        {
            Name = name, SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            GuttersDrawLineNumbers = true, GuttersDrawFoldGutter = true, LineFolding = true,
            IndentUseSpaces = true, IndentSize = 2, IndentAutomatic = true, AutoBraceCompletionHighlightMatching = true,
            DeselectOnFocusLossEnabled = false, WrapMode = LineWrappingMode.None, SyntaxHighlighter = syntax,
            _query = new() { Name = name + "Search", PlaceholderText = "查找文本或输入 :行号　Ctrl+F",
                SizeFlagsHorizontal = SizeFlags.ExpandFill, ClearButtonEnabled = true },
            _location = new() { CustomMinimumSize = new(156, 0), Modulate = ContentEditorStyle.Muted }
        };
        bar.AddChild(field._query);
        ContentEditorControls.ActionButton(bar, "上一个", () => field.FindMatch(true), name + "Previous").TooltipText = "Shift+F3";
        ContentEditorControls.ActionButton(bar, "下一个", () => field.FindMatch(false), name + "Next").TooltipText = "F3";
        bar.AddChild(field._location);
        field.AddThemeColorOverride("line_number_color", new("94a9bf"));
        field.AddThemeColorOverride("folding_color", new("91aec5"));
        page.AddChild(field);
        field._query.TextSubmitted += _ => field.FindMatch(false);
        field._query.TextChanged += value =>
        {
            field.SetSearchText(value.StartsWith(':') ? "" : value);
            field.UpdatePosition();
        };
        field.CaretChanged += field.UpdatePosition;
        field.TextChanged += field.ClearIssue;
        field.LoadText(text);
        return field;
    }

    public void LoadText(string text)
    {
        ClearIssue();
        Text = text;
        ClearUndoHistory();
        UpdatePosition();
    }

    private void UpdatePosition() => _location.Text = $"第 {GetCaretLine() + 1} 行　{GetCaretColumn() + 1} 列";

    public override void _Input(InputEvent input)
    {
        if (!IsVisibleInTree() || input is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (key.CtrlPressed && key.Keycode == Key.F)
        {
            if (HasSelection() && GetSelectionFromLine() == GetSelectionToLine())
            {
                _query.Text = GetSelectedText();
                SetSearchText(_query.Text);
            }
            ContentEditorControls.FocusSearch(_query);
        }
        else if (key.Keycode == Key.F3) FindMatch(key.ShiftPressed);
        else if (_query.HasFocus() && key.Keycode == Key.Escape) GrabFocus();
        else return;
        GetViewport().SetInputAsHandled();
    }

    private void FindMatch(bool backwards)
    {
        string value = _query.Text;
        if (value.Length == 0) { _query.GrabFocus(); return; }
        if (value.StartsWith(':') && int.TryParse(value.AsSpan(1), out int number))
        {
            if (number < 1 || number > GetLineCount()) { _location.Text = $"共 {GetLineCount()} 行"; return; }
            GoTo(number - 1, 0);
            GrabFocus();
            return;
        }
        int line = GetCaretLine(), column = GetCaretColumn();
        if (backwards)
        {
            if (HasSelection()) { line = GetSelectionFromLine(); column = GetSelectionFromColumn(); }
            if (column > 0) column--;
            else
            {
                line = line > 0 ? line - 1 : GetLineCount() - 1;
                column = GetLine(line).EnumerateRunes().Count();
            }
        }
        Vector2I match = Search(value, backwards ? (uint)SearchFlags.Backwards : 0, line, column);
        if (match.X < 0) { _location.Text = "没有找到"; return; }
        int end = match.X + value.EnumerateRunes().Count();
        GoTo(match.Y, end);
        Select(match.Y, match.X, match.Y, end);
    }

    private void GoTo(int line, int column)
    {
        UnfoldLine(line);
        Deselect();
        SetCaretLine(line);
        SetCaretColumn(column);
        CenterViewportToCaret();
        UpdatePosition();
    }

    private void ClearIssue()
    {
        if (_errorLine >= 0 && _errorLine < GetLineCount()) SetLineBackgroundColor(_errorLine, Colors.Transparent);
        _errorLine = -1;
    }

    public string Explain(Exception error)
    {
        ClearIssue();
        if (error is not JsonException { LineNumber: long line, BytePositionInLine: long offset } ||
            line < 0 || line >= GetLineCount()) return error.Message;
        // The serializer reports a UTF-8 byte position. Godot uses Unicode code points.
        int column = 0;
        foreach (var rune in GetLine((int)line).EnumerateRunes())
        {
            if (offset < rune.Utf8SequenceLength) break;
            offset -= rune.Utf8SequenceLength;
            column++;
        }
        _errorLine = (int)line;
        GoTo(_errorLine, column);
        SetLineBackgroundColor(_errorLine, new("783e46"));
        GrabFocus();
        return $"第 {line + 1} 行第 {column + 1} 列。{error.Message}";
    }
}
