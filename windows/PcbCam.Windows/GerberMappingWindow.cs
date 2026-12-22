using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ComboBox = System.Windows.Controls.ComboBox; using Button = System.Windows.Controls.Button; using MessageBox = System.Windows.MessageBox; using Orientation = System.Windows.Controls.Orientation; using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace PcbCam.Windows;

internal sealed class GerberMappingWindow : Window
{
    private static readonly (string Name, string Label, bool Required)[] Roles =
    {
        ("Gerber_TopLayer.GTL", "Top copper", true),
        ("Gerber_BottomLayer.GBL", "Bottom copper", true),
        ("Gerber_TopSolderMaskLayer.GTS", "Top solder mask", true),
        ("Gerber_BottomSolderMaskLayer.GBS", "Bottom solder mask", true),
        ("Gerber_TopSilkscreenLayer.GTO", "Top silkscreen", true),
        ("Gerber_BoardOutlineLayer.GKO", "Board outline", true),
        ("Drill_PTH_Through.DRL", "Through drill", true),
        ("Gerber_BottomSilkscreenLayer.GBO", "Bottom silkscreen (optional)", false),
        ("Drill_PTH_Through_Via.DRL", "Via drill (optional)", false)
    };
    private readonly string _source;
    private readonly List<(string Name, bool Required, ComboBox Box)> _choices = new();
    private string? _mappedZip;
    private bool _needsMapping;
    private GerberMappingWindow(string source)
    {
        _source = source;
        using var archive = ZipFile.OpenRead(source);
        var names = archive.Entries.Where(e => !string.IsNullOrEmpty(e.Name)).Select(e => e.FullName).ToArray();
        if (names.Length == 0 || names.Distinct(StringComparer.Ordinal).Count() != names.Length) throw new InvalidDataException("ZIP is empty or contains duplicate entry names.");
        _needsMapping = Roles.Any(r => r.Required && !names.Contains(r.Name, StringComparer.Ordinal));
        if (!_needsMapping) return;
        Title = "Map Gerber files"; Width = 620; Height = 500; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(16) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, Margin = new Thickness(4) };
        var ok = new Button { Content = "Use mapping", IsDefault = true, MinWidth = 110, Margin = new Thickness(4) };
        ok.Click += (_, _) => AcceptMapping();
        buttons.Children.Add(cancel); buttons.Children.Add(ok);
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        var form = new StackPanel();
        form.Children.Add(new TextBlock { Text = "Expected filenames are missing. Select the matching ZIP entry for each role. The original ZIP will not be changed.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        foreach (var role in Roles)
        {
            form.Children.Add(new TextBlock { Text = role.Label + " - " + role.Name, Margin = new Thickness(0, 6, 0, 2) });
            var box = new ComboBox { MinWidth = 400, Margin = new Thickness(0, 0, 0, 4) };
            box.Items.Add("(none)"); foreach (var name in names) box.Items.Add(name);
            box.SelectedItem = names.Contains(role.Name, StringComparer.Ordinal) ? role.Name : "(none)";
            _choices.Add((role.Name, role.Required, box)); form.Children.Add(box);

        }
        root.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

    }
    public static string? Prepare(Window owner, string source)
    {
        var dialog = new GerberMappingWindow(source) { Owner = owner };
        if (!dialog._needsMapping) return source;
        return dialog.ShowDialog() == true ? dialog._mappedZip : null;

    }
    private void AcceptMapping()
    {
        if (_choices.Any(c => c.Required && (string?)c.Box.SelectedItem == "(none)")) { MessageBox.Show(this, "Map every required role."); return; }
        var selected = _choices.Where(c => (string?)c.Box.SelectedItem != "(none)").ToList();
        if (selected.Select(c => (string)c.Box.SelectedItem).Distinct(StringComparer.Ordinal).Count() != selected.Count) { MessageBox.Show(this, "Choose a different file for each role."); return; }
        var dir = Path.Combine(Path.GetTempPath(), "PcbCam-map-" + Guid.NewGuid().ToString("N"));
        try{
Directory.CreateDirectory(dir);
var destination = Path.Combine(dir, Path.GetFileName(_source));
            using (var input = ZipFile.OpenRead(_source))
            using (var output = ZipFile.Open(destination, ZipArchiveMode.Create))
            {
                foreach (var choice in selected) { using var from = input.GetEntry((string)choice.Box.SelectedItem)!.Open(); using var to = output.CreateEntry(choice.Name).Open(); from.CopyTo(to); }

            }
            _mappedZip = destination;
            DialogResult = true;

        }
        catch (Exception ex) { try { Directory.Delete(dir, true); } catch { } MessageBox.Show(this, "Could not map the ZIP: " + ex.Message); }
    }
}