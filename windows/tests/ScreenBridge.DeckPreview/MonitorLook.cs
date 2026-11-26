using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using ScreenBridge.App;
using ScreenBridge.Protocol;

namespace ScreenBridge.DeckPreview;

internal static partial class Program
{
    /// <summary>
    /// What a monitoring key looks like before a reading arrives and after,
    /// with and without its title.
    /// </summary>
    /// <remarks>
    /// A monitoring key has two faces: until the reading arrives it is the
    /// key's icon, and once it does the reading takes the whole face with an
    /// identity drawing of its own in the corner. Nothing rendered both, so
    /// "before" and "after" were only ever seen one at a time, on a running
    /// machine, by chance.
    /// </remarks>
    private static void RenderMonitorLook(string output)
    {
        Directory.CreateDirectory(output);
        string[] styles = ["text", "circle", "linear-bar", "sparkline"];
        string[] metrics = ["cpu.usage", "gpu.temperature", "memory.usage", "storage.usage"];
        // Four pages, so the window's navigation renders with its dots.
        var layout = new VirtualDeckLayout
        {
            Columns = 4,
            Rows = 4,
            Pages = [new VirtualDeckPage { Name = "Main" }, new VirtualDeckPage { Name = "Two" },
                new VirtualDeckPage { Name = "Three" }, new VirtualDeckPage { Name = "Four" }],
        };
        for (int row = 0; row < 4; row++)
        {
            bool showTitle = row % 2 == 0;
            for (int column = 0; column < styles.Length; column++)
            {
                layout.Pages[0].Buttons.Add(new VirtualDeckButton
                {
                    Id = $"r{row}c{column}",
                    Column = column,
                    Row = row,
                    Title = MonitorTitle(metrics[column]),
                    ShowTitle = showTitle,
                    Icon = MonitorIcon(metrics[column]),
                    Color = "#34D6C4",
                    Action = "monitor",
                    Value = metrics[column],
                    Actions =
                    [
                        new VirtualDeckAction
                        {
                            Type = "monitor",
                            Value = metrics[column],
                            Settings = new Dictionary<string, string>
                            {
                                ["visualization"] = styles[column],
                                ["minimum"] = "0",
                                ["maximum"] = "100",
                                ["unit"] = metrics[column].Contains("temperature") ? "°C" : "%",
                                ["label"] = MonitorTitle(metrics[column]),
                            },
                        },
                    ],
                });
            }
        }

        object window = Activator.CreateInstance(
            typeof(VirtualDeckOverlayWindow),
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            null, [layout], null)!;
        var view = (Window)window;
        view.ShowInTaskbar = false;
        view.Left = -4000;
        view.Top = -4000;
        if (Field("_profileTimer")?.GetValue(window)
            is System.Windows.Threading.DispatcherTimer timer) timer.Stop();
        view.Show();
        (Field("_spotifyObservation")?.GetValue(window)
            as System.Threading.CancellationTokenSource)?.Cancel();
        Pump();

        // Rows 0 and 1 stay as they are: no reading has arrived, so they show
        // what a key shows before monitoring starts.
        MethodInfo apply = typeof(VirtualDeckOverlayWindow).GetMethod(
            "ApplyState", BindingFlags.Instance | BindingFlags.NonPublic)!;
        double[] values = [42, 67, 73, 58];
        for (int row = 2; row < 4; row++)
        {
            for (int column = 0; column < styles.Length; column++)
            {
                apply.Invoke(window, [new VirtualDeckState
                {
                    ButtonId = $"r{row}c{column}",
                    Enabled = true,
                    StateKnown = true,
                    Monitor = new VirtualDeckMonitorState
                    {
                        Metric = metrics[column],
                        Visualization = styles[column],
                        Value = values[column],
                        Minimum = 0,
                        Maximum = 100,
                        Unit = metrics[column].Contains("temperature") ? "°C" : "%",
                        Label = MonitorTitle(metrics[column]),
                        History = [20, 26, 25, 49, 43, 70, 55, 76, 66, 58],
                    },
                }]);
            }
        }
        Pump();
        SaveAuditBitmap(Path.Combine(output, "monitor-look.png"),
            CaptureAuditElement(view, (int)view.Width, (int)view.Height));
        view.Close();
        Console.WriteLine("rows 1-2: before a reading (title on, title off); "
            + "rows 3-4: after (title on, title off)");
    }

    /// <summary>
    /// A reading at the shapes a key can be given, both ways round.
    /// </summary>
    /// <remarks>
    /// The face rearranges itself with the shape it is handed, and a tall
    /// key is not a wide one turned on its side: the ring, the number and
    /// the heading each decide their own size from the shorter edge. Nothing
    /// rendered those shapes together, so each was judged on its own on
    /// whatever deck happened to use it.
    /// </remarks>
    private static void RenderMonitorSizes(string output)
    {
        Directory.CreateDirectory(output);
        foreach (string style in new[] { "circle", "text", "linear-bar", "sparkline" })
        {
            RenderMonitorShapes(output, style);
        }
    }

    private static void RenderMonitorShapes(string output, string style)
    {
        // Every shape and its transpose, so the two can be compared directly.
        (int Columns, int Rows)[] shapes =
            [(1, 2), (2, 1), (1, 3), (3, 1), (2, 3), (3, 2), (2, 4), (4, 2), (3, 3)];
        var layout = new VirtualDeckLayout { Columns = 13, Rows = 10, Pages = [new VirtualDeckPage()] };
        int column = 0;
        int row = 0;
        int tallest = 0;
        foreach ((int columns, int rows) in shapes)
        {
            if (column + columns > layout.Columns)
            {
                column = 0;
                row += tallest + 1;
                tallest = 0;
            }
            layout.Pages[0].Buttons.Add(new VirtualDeckButton
            {
                Id = $"{style}-{columns}x{rows}",
                Column = column,
                Row = row,
                ColumnSpan = columns,
                RowSpan = rows,
                Title = $"{columns}x{rows}",
                ShowTitle = true,
                Icon = "gpu",
                Color = "#34D6C4",
                Action = "monitor",
                Value = "gpu.temperature",
                Actions =
                [
                    new VirtualDeckAction
                    {
                        Type = "monitor",
                        Value = "gpu.temperature",
                        Settings = new Dictionary<string, string>
                        {
                            ["visualization"] = style,
                            ["minimum"] = "0",
                            ["maximum"] = "100",
                            ["unit"] = "°C",
                            ["label"] = $"{columns}x{rows}",
                        },
                    },
                ],
            });
            column += columns;
            tallest = Math.Max(tallest, rows);
        }

        object window = Activator.CreateInstance(
            typeof(VirtualDeckOverlayWindow),
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            null, [layout], null)!;
        var view = (Window)window;
        view.ShowInTaskbar = false;
        view.Left = -4000;
        view.Top = -4000;
        if (Field("_profileTimer")?.GetValue(window)
            is System.Windows.Threading.DispatcherTimer timer) timer.Stop();
        view.Show();
        (Field("_spotifyObservation")?.GetValue(window)
            as System.Threading.CancellationTokenSource)?.Cancel();
        Pump();
        MethodInfo apply = typeof(VirtualDeckOverlayWindow).GetMethod(
            "ApplyState", BindingFlags.Instance | BindingFlags.NonPublic)!;
        foreach (VirtualDeckButton key in layout.Pages[0].Buttons)
        {
            apply.Invoke(window, [new VirtualDeckState
            {
                ButtonId = key.Id,
                Enabled = true,
                StateKnown = true,
                Monitor = new VirtualDeckMonitorState
                {
                    Metric = "gpu.temperature",
                    Visualization = style,
                    Value = 67,
                    Minimum = 0,
                    Maximum = 100,
                    Unit = "°C",
                    // A wide key shares its top row between the name and the
                    // reading: give it a real name, long enough to need the room.
                    Label = key.ColumnSpan > key.RowSpan ? "GPU usage" : key.Title,
                    History = [20, 26, 25, 49, 43, 70, 55, 76, 66, 58],
                },
            }]);
        }
        Pump();
        SaveAuditBitmap(Path.Combine(output, $"monitor-sizes-{style}.png"),
            CaptureAuditElement(view, (int)view.Width, (int)view.Height));
        view.Close();
        Console.WriteLine($"{style}: 1x2 2x1 1x3 3x1 2x3 3x2 2x4 4x2 3x3");
    }

    private static string MonitorTitle(string metric) => metric switch
    {
        "cpu.usage" => "CPU",
        "gpu.temperature" => "GPU temp",
        "memory.usage" => "Memory",
        _ => "Storage",
    };

    private static string MonitorIcon(string metric) => metric switch
    {
        "cpu.usage" => "chip",
        "gpu.temperature" => "gpu",
        "memory.usage" => "memory",
        _ => "storage",
    };
}
