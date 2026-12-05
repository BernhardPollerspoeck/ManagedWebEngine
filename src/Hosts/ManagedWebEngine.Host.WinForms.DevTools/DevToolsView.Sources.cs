using System.Collections.Specialized;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using ManagedWebEngine.Host.DevTools;

namespace ManagedWebEngine.Host.WinForms.DevTools;

/// <summary>
/// The Sources tab: the scripts of the page (<see cref="DebuggerScriptParsed"/>; only of documents loaded while the inspector is
/// open, otherwise a hint asks for a reload), the source of the selected one with line numbers (a click on a number sets or
/// removes a breakpoint), and while the page is paused (<see cref="DebuggerPaused"/>) a banner, Resume and the step buttons
/// (also F8, F10, F11 and Shift+F11), the current line, the call stack and the scopes of the selected frame. The console
/// evaluates on the selected frame while paused (<see cref="EvaluateOnCallFrame"/>).
/// </summary>
public sealed partial class DevToolsView
{
    private static readonly Color BreakpointColor = Color.FromArgb(0x1A, 0x73, 0xE8);
    private static readonly Color PausedLineColor = Color.FromArgb(0xFF, 0xF3, 0xB0);
    private static readonly Color BannerColor = Color.FromArgb(0xFF, 0xF8, 0xD6);

    private static readonly string[] ExceptionModes = ["Don't pause on exceptions", "Pause on uncaught exceptions", "Pause on all exceptions"];

    private readonly ListBox _scriptList = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, IntegralHeight = false };
    private readonly ListView _sourceLines = new()
    {
        View = View.Details, FullRowSelect = true, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.None, Dock = DockStyle.Fill,
        Font = Monospace, BorderStyle = BorderStyle.None,
    };
    private readonly Label _pausedText = new()
    {
        Dock = DockStyle.Top, Height = 24, BackColor = BannerColor, Padding = new Padding(6, 4, 6, 0), Visible = false,
    };
    private readonly Button _resume = new() { Text = "Pause (F8)", AutoSize = true };
    private readonly Button _stepOver = new() { Text = "Step over (F10)", AutoSize = true, Enabled = false };
    private readonly Button _stepInto = new() { Text = "Step into (F11)", AutoSize = true, Enabled = false };
    private readonly Button _stepOut = new() { Text = "Step out (Shift+F11)", AutoSize = true, Enabled = false };
    private readonly ComboBox _exceptionMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
    private readonly Label _noScripts = new()
    {
        Text = "No scripts. The debugger sees the scripts of pages loaded while the inspector is open: reload the page to debug it.",
        Dock = DockStyle.Top,
        Height = 40,
        ForeColor = MutedColor,
        Padding = new Padding(8, 6, 8, 0),
    };
    private readonly ListBox _callStack = new() { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, IntegralHeight = false };
    private readonly TreeView _scopes = new() { Dock = DockStyle.Fill, Font = Monospace, BorderStyle = BorderStyle.None };

    internal ListBox ScriptList => _scriptList;

    internal ListView SourceLines => _sourceLines;

    /// <summary>The banner of a pause, with its reason.</summary>
    internal Label PausedText => _pausedText;

    internal ListBox CallStack => _callStack;

    internal Label NoScriptsHint => _noScripts;

    internal ComboBox ExceptionMode => _exceptionMode;

    internal TreeView Scopes => _scopes;

    internal IReadOnlyCollection<(string Url, int Line)> Breakpoints => _inspector.Sources.Breakpoints;

    private Control CreateSources()
    {
        var sources = _inspector.Sources;
        _resume.Click += (_, _) => ResumeOrPause();
        _stepOver.Click += (_, _) => Step(ResumeAction.StepOver);
        _stepInto.Click += (_, _) => Step(ResumeAction.StepInto);
        _stepOut.Click += (_, _) => Step(ResumeAction.StepOut);
        _exceptionMode.Items.AddRange(ExceptionModes);
        _exceptionMode.SelectedIndex = 0;
        _exceptionMode.SelectedIndexChanged += (_, _) => sources.PauseOnExceptions = (PauseOnExceptions)Math.Max(0, _exceptionMode.SelectedIndex);
        _scriptList.DisplayMember = nameof(ScriptItem.Label);
        _scriptList.SelectedIndexChanged += (_, _) =>
        {
            if (_scriptList.SelectedItem is ScriptItem { Script: var script } && script != sources.ShownScript)
            {
                sources.ShowScript(script);
            }
        };
        _callStack.SelectedIndexChanged += (_, _) =>
        {
            if (_callStack.SelectedIndex >= 0 && _callStack.SelectedIndex != sources.SelectedFrame)
            {
                sources.SelectFrame(_callStack.SelectedIndex);
            }
        };
        _sourceLines.Columns.Add("Line", 50, HorizontalAlignment.Right);
        _sourceLines.Columns.Add("Code", 2000);
        // A click on a line number sets or removes the breakpoint on that line.
        _sourceLines.MouseClick += (_, e) =>
        {
            if (_sourceLines.HitTest(e.Location) is { Item: { Tag: int line } item, SubItem: { } cell } && item.SubItems.IndexOf(cell) == 0)
            {
                ToggleBreakpoint(line);
            }
        };
        sources.Scripts.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is { } added)
            {
                foreach (DebuggerScriptParsed script in added)
                {
                    _scriptList.Items.Add(new ScriptItem(script, sources.ScriptLabel(script)));
                }
            }
            else
            {
                _scriptList.Items.Clear();
            }

            _noScripts.Visible = sources.Scripts.Count == 0;
        };
        BindPropertyTree(_scopes);
        sources.Scopes.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is { } added)
            {
                foreach (RemoteObjectNode scope in added)
                {
                    _scopes.Nodes.Add(PropertyItem(scope));
                }
            }
            else
            {
                _scopes.Nodes.Clear();
            }
        };
        sources.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(SourcesModel.Paused):
                    ShowPause(sources.Paused);
                    break;
                case nameof(SourcesModel.SelectedFrame):
                    _callStack.SelectedIndex = sources.Paused is null ? -1 : sources.SelectedFrame;
                    break;
                case nameof(SourcesModel.ShownScript):
                    if (sources.ShownScript is { } shown)
                    {
                        _scriptList.SelectedIndex = sources.Scripts.IndexOf(shown);
                        ShowSource(shown);
                    }
                    else
                    {
                        _sourceLines.Items.Clear();
                    }

                    break;
            }
        };

        var center = new Panel { Dock = DockStyle.Fill };
        center.Controls.AddRange([_sourceLines, _noScripts, _pausedText, Toolbar(_resume, _stepOver, _stepInto, _stepOut, _exceptionMode)]);

        var side = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 4 };
        side.Panel1.Controls.AddRange([_callStack, SectionHeader("Call stack")]);
        side.Panel2.Controls.AddRange([_scopes, SectionHeader("Scope")]);

        var right = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 4 };
        right.Panel1.Controls.Add(center);
        right.Panel2.Controls.Add(side);
        right.HandleCreated += (_, _) => right.SplitterDistance = right.Width * 3 / 5;

        var outer = new SplitContainer { SplitterWidth = 4, FixedPanel = FixedPanel.Panel1 };
        outer.Panel1.Controls.AddRange([_scriptList, SectionHeader("Scripts")]);
        outer.Panel2.Controls.Add(right);
        outer.HandleCreated += (_, _) => outer.SplitterDistance = Math.Min(160, outer.Width / 3);
        return outer;
    }

    /// <summary>F8: resumes a paused page, pauses a running one.</summary>
    internal void ResumeOrPause() => _inspector.Sources.ResumeOrPause();

    internal void Step(ResumeAction action) => _inspector.Sources.Step(action);

    /// <summary>Sets or removes the breakpoint on a line of the shown script (a click on its line number).</summary>
    internal void ToggleBreakpoint(int line) => _inspector.Sources.ToggleBreakpoint(line);

    /// <summary>
    /// A pause shows the banner, enables the steps, fills the call stack and brings the Sources tab forward; without a pause the
    /// banner, step buttons, call stack and scopes go, and F8 pauses again.
    /// </summary>
    private void ShowPause(DebuggerPaused? paused)
    {
        _resume.Text = paused is null ? "Pause (F8)" : "Resume (F8)";
        _stepOver.Enabled = _stepInto.Enabled = _stepOut.Enabled = paused is not null;
        _pausedText.Text = _inspector.Sources.PauseText;
        _pausedText.Visible = paused is not null;
        _callStack.Items.Clear();
        if (paused is null)
        {
            return;
        }

        foreach (var frame in paused.CallFrames)
        {
            _callStack.Items.Add(SourcesModel.FrameLabel(frame));
        }

        _tabs.SelectedIndex = SourcesTabIndex;
    }

    private void ShowSource(DebuggerScriptParsed script)
    {
        var pausedLine = _inspector.Sources.PausedLine;
        var lines = script.Source.Split('\n');
        ListViewItem? current = null;
        _sourceLines.BeginUpdate();
        _sourceLines.Items.Clear();
        for (var i = 0; i < lines.Length; i++)
        {
            var line = script.LineOffset + i + 1;
            var hasBreakpoint = _inspector.Sources.HasBreakpoint(script.Url, line);
            var item = new ListViewItem([line.ToString(CultureInfo.InvariantCulture), lines[i].TrimEnd('\r')]) { Tag = line, UseItemStyleForSubItems = false };
            item.SubItems[0].ForeColor = hasBreakpoint ? Color.White : MutedColor;
            item.SubItems[0].BackColor = hasBreakpoint ? BreakpointColor : SystemColors.Window;
            if (line == pausedLine)
            {
                item.SubItems[1].BackColor = PausedLineColor;
                current = item;
            }

            _sourceLines.Items.Add(item);
        }

        _sourceLines.EndUpdate();
        current?.EnsureVisible();
    }

    /// <summary>A script in the list: its label ("page.html (10)").</summary>
    internal sealed record ScriptItem(DebuggerScriptParsed Script, string Label);
}
