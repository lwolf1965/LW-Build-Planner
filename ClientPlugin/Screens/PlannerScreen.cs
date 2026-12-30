using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ClientPlugin.Game;
using ClientPlugin.Policy;
using ClientPlugin.Tools;
using Keen.VRage.UI.Screens;

namespace ClientPlugin.Screens;

/// <summary>
/// The planner window: build list, parts check (need / stock / on order / missing), problems, and the progress of the
/// running order (per part: done / ordered, status, and what each crafter still has).
/// Opened with Ctrl+N anywhere in a world or from the plugin's config button in Pulsar.
/// In the G menu + adds blocks directly; in the window every change is a button.
/// Every change to the list is made here with buttons, never with stray keys. Texts come from Policy/Tr (13 languages).
/// Under the title: the grid selector (Auto, or one of the grids within 1 km; Lone 2026-12-30).
/// The window only shows snapshots of the chosen grid's plan (GridPlans.Current: its List, LastView, Orders.Lines) and queues actions for the game
/// thread; it never touches the world. Redrawn once a second while open.
/// Layout: Grid with the cards in a ScrollViewer in the * row, so the buttons always stay on screen. The window is
/// redrawn only when its data changed, and the scroll position is put back afterwards, so reading a long order is calm.
/// </summary>
internal class PlannerScreen : ScreenView
{
    private static readonly IBrush Head = new SolidColorBrush(Color.FromRgb(140, 200, 220));
    private static readonly IBrush Dim = new SolidColorBrush(Color.FromRgb(160, 170, 175));
    private static readonly IBrush Bad = new SolidColorBrush(Color.FromRgb(255, 110, 100));
    private static readonly IBrush Warn = new SolidColorBrush(Color.FromRgb(255, 200, 90));
    private static readonly IBrush Good = new SolidColorBrush(Color.FromRgb(130, 220, 140));
    private static readonly IBrush Busy = new SolidColorBrush(Color.FromRgb(110, 185, 255));
    private static readonly IBrush Track = new SolidColorBrush(Color.FromArgb(130, 70, 82, 92));
    private static readonly IBrush CardBack = new SolidColorBrush(Color.FromArgb(120, 22, 30, 36));
    private static readonly IBrush CardEdge = new SolidColorBrush(Color.FromArgb(150, 70, 96, 116));

    private static bool open;
    private StackPanel content;
    private ScrollViewer scroll;
    private TextBlock elapsedText;
    private DispatcherTimer timer;
    private TextBlock title;
    private ComboBox gridBox;
    /// <summary>The menu the selector was filled from; a newer one refills it.</summary>
    private GridMenu gridMenu;
    /// <summary>The selector is being filled: its SelectionChanged is not a click.</summary>
    private bool fillingGrids;
    /// <summary>The plan on the screen (GridPlans.Current when last drawn); null: no grid with crafters is near. Every button acts on it.</summary>
    private GridPlan shown;
    /// <summary>The first look for the nearest grid was answered.</summary>
    private bool found;
    private Button check, orderAll, orderMissing, clearList;
    /// <summary>Set when an order button is clicked: the order buttons stay off until the game thread has answered
    /// (a newer check result) or 3 s have passed, so a second click cannot order everything twice.</summary>
    private DateTime waitingSince = DateTime.MinValue;
    private DateTime viewBeforeClick;
    private string lastDrawn;
    /// <summary>Settings "Confirm clearing": the button ("clear" or "stop") waiting for its second click, and since when.</summary>
    private string armed;
    private DateTime armedAt;

    /// <summary>Opens the window (UI thread). Does nothing when it is already open.</summary>
    public static void Open()
    {
        if (open) return;
        try
        {
            GameLanguage.Refresh(); // the window is built in the game's language
            var sharedUi = GameAccess.GetSharedUI();
            if (sharedUi == null)
            {
                PluginLog.Warn("Planner window: the game UI is not available.");
                return;
            }
            GridPlans.Look(); // the nearest grid, and a check of its list
            sharedUi.CreateScreen<PlannerScreen>(new PlannerScreenViewModel(), showCursor: true);
        }
        catch (Exception e)
        {
            PluginLog.Error("Planner window failed to open: " + e);
        }
    }

    public PlannerScreen()
    {
        title = new TextBlock
        {
            Text = "LW Build Planner", FontSize = 21, Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var close = new Button
        {
            Content = "X", Width = 30, Height = 30, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Right,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        close.Click += (_, _) => Dispose();
        // Settings: the window closes and the settings dialog opens (Ctrl+N brings the window back with the new settings).
        var settings = new Button
        {
            Content = Tr.T("btn.settings"), Height = 30, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(settings, SmallTip(Tr.T("tip.settings")));
        settings.Click += (_, _) =>
        {
            PluginLog.Info("Window: 'Settings' clicked");
            Dispose();
            Dispatcher.UIThread.Post(() => Plugin.Instance?.OpenConfigDialog(), DispatcherPriority.Background);
        };
        var titleBar = new Grid();
        titleBar.Children.Add(title);
        titleBar.Children.Add(settings);
        titleBar.Children.Add(close);

        gridBox = new ComboBox
        {
            MinWidth = 360, MaxWidth = 640, Height = 32, MinHeight = 0, FontSize = 15, Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, IsVisible = false,
        };
        ToolTip.SetTip(gridBox, SmallTip(Tr.T("tip.grid")));
        ToolTip.SetPlacement(gridBox, PlacementMode.Top); // never over the opened list
        ToolTip.SetShowDelay(gridBox, 700);
        gridBox.SelectionChanged += (_, _) =>
        {
            if (fillingGrids || gridBox.SelectedItem is not ComboBoxItem item) return;
            try { GridPlans.Choose(item.Tag as GridEntry); } // Auto has no entry
            catch (Exception e) { PluginLog.Error("Grid selector failed: " + e); }
        };
        var top = new StackPanel { Orientation = Orientation.Vertical };
        top.Children.Add(titleBar);
        top.Children.Add(gridBox);

        content = new StackPanel { Orientation = Orientation.Vertical, Spacing = 2, Margin = new Thickness(12, 8, 12, 8) };
        scroll = new ScrollViewer
        {
            Content = content, Margin = new Thickness(0, 12, 0, 12),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = new SolidColorBrush(Color.FromArgb(96, 41, 54, 62)),
        };

        // WrapPanel: longer button texts (other languages) go on to a second row instead of leaving the window.
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        check = MakeButton(Tr.T("btn.check"), Tr.T("tip.check"), GridPlans.Look);
        buttons.Children.Add(check);
        orderAll = MakeButton(Tr.T("btn.orderAll"), Tr.T("tip.orderAll"), () => Order(OrderMode.All));
        buttons.Children.Add(orderAll);
        orderMissing = MakeButton(Tr.T("btn.orderMissing"), Tr.T("tip.orderMissing"), () => Order(OrderMode.Missing));
        buttons.Children.Add(orderMissing);
        clearList = MakeButton(Tr.T("btn.clearList"), Tr.T("tip.clearList"), () =>
        {
            if (shown is not { } plan || !Confirmed("clear")) return;
            plan.List.Clear();
            PlannerEngine.Enqueue(c =>
            {
                // A new list starts clean: finished orders of the old list go too. Running orders stay (stop them in their box).
                if (!plan.Orders.LedgerForCheck.Active) plan.Orders.Reset();
                PlanService.Check(plan, c, OrderMode.None, quiet: true);
            });
        });
        buttons.Children.Add(clearList);
        // Log every press that reaches a button of the bar (also grey ones, which raise no Click): a press that is not
        // in the log never reached the button (something lay over it).
        buttons.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            foreach (var child in buttons.Children)
            {
                if (child is not Button button) continue;
                var at = e.GetPosition(button);
                if (at.X >= 0 && at.Y >= 0 && at.X <= button.Bounds.Width && at.Y <= button.Bounds.Height)
                    PluginLog.Info($"Window: '{button.Content}' pressed{(button.IsEnabled ? "" : " while off")}");
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        var layout = new Grid { Margin = new Thickness(16), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(top, 0);
        Grid.SetRow(scroll, 1);
        Grid.SetRow(buttons, 2);
        layout.Children.Add(top);
        layout.Children.Add(scroll);
        layout.Children.Add(buttons);

        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(230, 37, 47, 53)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(160, 66, 77, 99)),
            BorderThickness = new Thickness(1.5),
            // Up to 900 x 760 and never larger than the screen (40 px free on every side): the game scales its UI with
            // the screen height, so this is the same share of the screen at 1080p and 1440p and still fits on smaller ones.
            MaxWidth = 900, MaxHeight = 760, Margin = new Thickness(40),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            Child = layout,
        };
        var root = new Grid { Background = new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0)) };
        root.Children.Add(border);

        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Background = Brushes.Transparent;
        Content = root;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        open = true;
        Redraw();
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) }; // answers within a quarter second
        timer.Tick += (_, _) => Redraw();
        timer.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        timer?.Stop();
        timer = null;
        open = false;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Order all / Order missing: both order buttons go off at once until the game thread has answered.</summary>
    private void Order(OrderMode mode, bool orderWhatFits = false)
    {
        if (shown is not { } plan) return;
        // Order all while orders run would make everything twice: say so instead of ordering (the button stays
        // clickable, so a click always gets an answer). Problems are answered by the check itself.
        if (mode == OrderMode.All && plan.Orders.Lines.Any(o => o.State != OrderState.Done && o.State != OrderState.Stopped))
        {
            plan.Say(Tr.T("hud.ordersRunning"));
            return;
        }
        // A second order click before the answer came back (at most 3 s) is ignored, so a quick double click cannot
        // order everything twice. The buttons are not greyed out for this: switching a button off inside its own
        // click can leave it "pressed" in Avalonia, and then the next click is lost.
        var view = plan.LastView;
        var answered = view != null && view.Time > viewBeforeClick;
        if (!answered && DateTime.Now - waitingSince < TimeSpan.FromSeconds(3))
        {
            PluginLog.Info($"Window: order {mode} ignored, the previous order is still being answered");
            return;
        }
        PluginLog.Info($"Window: order {mode}{(orderWhatFits ? " (blueprint: what fits)" : "")} sent to the game thread");
        waitingSince = DateTime.Now;
        viewBeforeClick = view?.Time ?? DateTime.MinValue;
        PlannerEngine.Enqueue(c => PlanService.Check(plan, c, mode, orderWhatFits: orderWhatFits));
    }

    /// <summary>
    /// Settings "Confirm clearing" (off by default): the first click only arms the button (its text asks for a second
    /// click), a second click within 4 s does it. With the setting off every click counts at once.
    /// </summary>
    private bool Confirmed(string which, bool always = false)
    {
        // always: a blueprint already partly made is never removed with one click (Lone 2026-11-19).
        if (!always && !PlannerSettings.Current.ConfirmClear) return true;
        if (armed == which && DateTime.Now - armedAt <= TimeSpan.FromSeconds(4))
        {
            armed = null;
            return true;
        }
        armed = which;
        armedAt = DateTime.Now;
        PluginLog.Info($"Window: '{which}' waits for a second click");
        return false;
    }

    private Button MakeButton(string text, string tip, Action run)
    {
        // MinHeight = 0: the game's button style has a minimum height of its own, so a smaller Height would be ignored.
        var button = new Button { Content = text, Height = 34, MinHeight = 0, Padding = new Thickness(12, 2, 12, 2), FontSize = 15, Margin = new Thickness(3) };
        ToolTip.SetTip(button, SmallTip(tip));
        // The buttons sit at the bottom of the screen: a tooltip placed below has no room there and pops up over the
        // mouse, so the first click lands on the tooltip instead of the button. Above the button it never covers it.
        ToolTip.SetPlacement(button, PlacementMode.Top);
        ToolTip.SetVerticalOffset(button, -6);
        ToolTip.SetShowDelay(button, 700);
        button.Click += (_, _) =>
        {
            try
            {
                PluginLog.Info($"Window: '{text}' clicked");
                run();
                lastDrawn = null; // show the result as soon as it is there
                Dispatcher.UIThread.Post(Redraw, DispatcherPriority.Background); // after the click, never inside it
            }
            catch (Exception e) { PluginLog.Error("Planner button failed: " + e); }
        };
        return button;
    }

    /// <summary>
    /// Fills the selector after every look (window opened, Check, a grid selected). Not while its list is open: the
    /// lines would move under the mouse. Hidden while no grid is in range.
    /// </summary>
    private void FillGrids()
    {
        var menu = GridPlans.Menu;
        if (menu == null || ReferenceEquals(menu, gridMenu) || gridBox.IsDropDownOpen) return;
        gridMenu = menu;
        fillingGrids = true;
        try
        {
            gridBox.Items.Clear();
            gridBox.Items.Add(GridItem(Tr.T("grid.auto", menu.AutoName), null));
            foreach (var entry in menu.Grids)
                gridBox.Items.Add(GridItem(Tr.T("grid.line", entry.Name, N((long)Math.Round(entry.Metres)), entry.Crafters), entry));
            var index = 0;
            for (var i = 0; i < menu.Grids.Count; i++)
                if (ReferenceEquals(menu.Grids[i].Grid, menu.Selected)) index = i + 1;
            gridBox.SelectedIndex = index;
            gridBox.IsVisible = menu.Grids.Count > 0;
        }
        finally { fillingGrids = false; }
    }

    private static ComboBoxItem GridItem(string text, GridEntry entry)
        => new() { Content = new TextBlock { Text = text, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis }, Tag = entry };

    /// <summary>The nearest grid is being looked for, or there is none in range: the window says so, only Check works.</summary>
    private void DrawNoGrid(bool looking)
    {
        orderAll.IsEnabled = orderMissing.IsEnabled = clearList.IsEnabled = false;
        check.IsEnabled = !looking;
        var stamp = looking ? "looking" : "no grid";
        if (stamp == lastDrawn) return;
        lastDrawn = stamp;
        content.Children.Clear();
        elapsedText = null;
        Line(Card(Tr.T("card.list")), Tr.T(looking ? "checking" : "hud.noGridNear"), looking ? Dim : Bad);
    }

    private void Redraw()
    {
        try
        {
            // Just opened: nothing is shown (or clickable) before the nearest grid is known. Check looks again later
            // without emptying the window.
            var looking = !found && GridPlans.Looking;
            if (!looking) found = true;
            shown = looking ? null : GridPlans.Current;
            if (!looking) FillGrids();
            title.Text = string.IsNullOrEmpty(shown?.Name) ? "LW Build Planner" : "LW Build Planner: " + shown.Name;
            if (shown is not { } target)
            {
                DrawNoGrid(looking);
                return;
            }
            var book = target.Orders;
            if (elapsedText != null) elapsedText.Text = book.ElapsedLabel(); // the clock runs without a rebuild

            var plan = target.List.Snapshot().OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var view = target.LastView;
            var orders = book.Lines;
            // Order all / Order missing are grey while the last check says they are blocked (short of ore, no space, ...):
            // "Order missing" stays open when storage covers what "Order all" lacks. Check (or any list change) checks
            // again, e.g. after mining. Every click still checks storage first (Order() ignores a click while the
            // previous one is answered), and running orders are answered with a notification.
            var allOk = view == null || view.CanBuild;
            orderAll.IsEnabled = plan.Count > 0 && allOk;
            orderMissing.IsEnabled = plan.Count > 0 && (allOk || view.MissingOk);
            clearList.IsEnabled = plan.Count > 0;
            check.IsEnabled = true; // also looks for the nearest grid again
            if (armed != null && DateTime.Now - armedAt > TimeSpan.FromSeconds(4))
            {
                armed = null; // the second click did not come: back to normal
                lastDrawn = null;
            }
            var clearText = armed == "clear" ? Tr.T("btn.confirm") : Tr.T("btn.clearList");
            if (!Equals(clearList.Content, clearText)) clearList.Content = clearText;

            // Rebuild only when something changed, so hovering and scrolling are not disturbed every second.
            var project = target.List.ProjectName;
            var stamp = target.Name + "#" + string.Join("|", plan.Select(p => p.Name + p.Count + (p.Project ? "p" : ""))) + "#" + project + "#" + armed + "#" + view?.Time.Ticks + "#"
                        + view?.ProjectFits + "#"
                        + book.OreShortText + "#"
                        + string.Join("|", orders.Select(o => $"{o.Item}{o.Done}/{o.Ordered}/{o.Waiting}/{o.Queued}/{o.State}{o.Detail}{o.Note}"));
            if (stamp == lastDrawn) return;
            lastDrawn = stamp;

            var offset = scroll.Offset;
            content.Children.Clear();
            elapsedText = null;

            // 1. Build list
            var list = Card(Tr.T("card.list"), Tr.T("hint.list", PlanLimits.Max(true), PlanLimits.Max(false)));
            if (plan.Count == 0) Line(list, Tr.T("empty"), Dim);
            foreach (var entry in plan.Where(p => !p.Project)) list.Children.Add(ListRow(entry, view));
            // The blueprint project (one at a time): a heading with its name, size and an X for the whole blueprint,
            // then its lines (no line limit). Hand-picked lines stay above it.
            var projectLines = plan.Where(p => p.Project).ToList();
            if (projectLines.Count > 0)
            {
                var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 2) };
                head.Children.Add(new TextBlock
                {
                    // In progress: which button ordered it (Lone 2026-11-20), so after a load it is clear the order goes on.
                    Text = Tr.T("list.project", project ?? "?", N(projectLines.Sum(p => (long)p.Count)), projectLines.Count)
                           + (book.ProjectOrderedWith is { } orderedWith
                               ? "  " + Tr.T("list.inProgress", Tr.T(orderedWith == "All" ? "btn.orderAll" : "btn.orderMissing")) : ""),
                    FontSize = 16, FontWeight = FontWeight.Bold, Foreground = Head, VerticalAlignment = VerticalAlignment.Center,
                });
                var dropArmed = armed == "project";
                var drop = new Button
                {
                    Content = dropArmed ? Tr.T("btn.confirm") : "X", Height = 24, MinWidth = 0, MinHeight = 0, FontSize = 13,
                    Width = dropArmed ? double.NaN : 26, Padding = dropArmed ? new Thickness(8, 0, 8, 0) : new Thickness(0),
                    HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                };
                ToolTip.SetTip(drop, SmallTip(Tr.T("tip.removeProject")));
                drop.Click += (_, _) =>
                {
                    try
                    {
                        PluginLog.Info("Window: 'remove blueprint' clicked");
                        if (Confirmed("project", target.List.ProjectStarted))
                        {
                            target.List.RemoveProject();
                            target.Refresh();
                        }
                        lastDrawn = null;
                        Dispatcher.UIThread.Post(Redraw, DispatcherPriority.Background); // rebuilt after its click, not inside it
                    }
                    catch (Exception e) { PluginLog.Error("Remove blueprint failed: " + e); }
                };
                head.Children.Add(drop);
                list.Children.Add(head);
                // M3: a blueprint short of ore is not ordered at all (half a ship would float and turn in space). Its
                // line says what ore it lacks; "Order what fits" orders now the whole blocks the ore allows (Lone
                // 2026-11-20: one click near the blueprint, no mode to switch); the rest keeps waiting here.
                if (view?.ProjectShort != null)
                {
                    var choice = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 2) };
                    choice.Children.Add(new TextBlock
                    {
                        Text = Tr.T("bp.waitsOre", view.ProjectShort), FontSize = 14, Foreground = Bad,
                        TextWrapping = TextWrapping.Wrap, MaxWidth = 520, VerticalAlignment = VerticalAlignment.Center,
                    });
                    var fits = MakeButton(Tr.T("btn.orderFits", N(view.ProjectFits)), Tr.T("tip.orderFits"), () => Order(OrderMode.Missing, true));
                    fits.Height = 26;
                    fits.FontSize = 13;
                    fits.Padding = new Thickness(8, 0, 8, 0);
                    fits.IsEnabled = view.ProjectFits > 0;
                    choice.Children.Add(fits);
                    list.Children.Add(choice);
                }
                foreach (var entry in projectLines) list.Children.Add(ListRow(entry, view));
            }

            // 2. Parts
            var parts = Card(Tr.T("card.parts") + (view == null ? "" : $"   ({Tr.T("parts.checked", view.Time.ToString("HH:mm:ss"))})"),
                Tr.T("hint.parts"));
            if (view == null) Line(parts, Tr.T("checking"), Dim);
            else if (view.Parts.Count == 0) Line(parts, Tr.T("nothingToCheck"), Dim);
            else
            {
                parts.Children.Add(Row(Dim, (Tr.T("col.part"), 280), (Tr.T("col.need"), 100), (Tr.T("col.stock"), 110), (Tr.T("col.onOrder"), 100), (Tr.T("col.missing"), 100)));
                foreach (var part in view.Parts)
                    parts.Children.Add(Row(part.Missing > 0 ? Warn : Good, (part.Item, 280), (N(part.Need), 100), (N(part.Stock), 110),
                        (N(part.Incoming), 100), (N(part.Missing), 100)));
                // Nothing missing: say whether storage alone has it or running orders cover part of it (Lone 2026-11-20:
                // "everything is in storage" read wrong while the parts were still on order).
                if (view.Parts.All(p => p.Missing == 0))
                    Line(parts, Tr.T(view.Parts.Any(p => p.Incoming > 0) ? "parts.covered" : "parts.haveAll"), Good);
            }

            // 3. Problems
            if (view != null && view.Alerts.Count > 0)
            {
                var problems = Card(view.CanBuild ? Tr.T("card.notes") : Tr.T("card.problems"),
                    view.CanBuild ? null : Tr.T("hint.problems"));
                foreach (var alert in view.Alerts)
                    Line(problems, alert.Text, alert.Level == AlertLevel.Error ? Bad : Warn);
                if (view.MissingNote != null) Line(problems, view.MissingNote, view.MissingOk ? Good : Bad);
            }

            // 4. Orders: progress per part, oldest order first
            var card = Card(Tr.T("card.orders"), Tr.T("hint.orders"));
            if (orders.Count == 0) Line(card, Tr.T("orders.none"), Dim);
            else
            {
                // The orders' own button sits in their box, so it cannot be taken for one of the list's buttons.
                // Running orders: "Stop orders". All of them finished (or stopped): the same place says "Remove orders".
                var over = orders.All(o => o.State == OrderState.Done || o.State == OrderState.Stopped);
                var stopText = over ? Tr.T("btn.removeOrders") : armed == "stop" ? Tr.T("btn.confirm") : Tr.T("btn.stopOrders");
                var stop = MakeButton(stopText, Tr.T(over ? "tip.removeOrders" : "tip.stopOrders"), () =>
                {
                    if (!over && !Confirmed("stop")) return; // removing finished orders needs no confirmation
                    PlannerEngine.Enqueue(_ => book.Reset());
                });
                stop.HorizontalAlignment = HorizontalAlignment.Right;
                stop.Height = 28;
                stop.FontSize = 14;
                card.Children.Add(stop);
                var ordered = orders.Sum(o => o.Ordered);
                var done = orders.Sum(o => o.Done);
                var finished = orders.Count(o => o.State == OrderState.Done);
                var allDone = finished == orders.Count;
                var headLine = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 6, 0, 4) };
                headLine.Children.Add(new TextBlock
                {
                    Text = allDone ? Tr.T("orders.allDone", N(done))
                                   : Tr.T("orders.progress", finished, orders.Count, N(done), N(ordered), ordered > 0 ? 100 * done / ordered : 0),
                    FontSize = 16, Foreground = allDone ? Good : Brushes.White, FontWeight = FontWeight.Bold,
                });
                elapsedText = new TextBlock { Text = book.ElapsedLabel(), FontSize = 14, Foreground = Dim, HorizontalAlignment = HorizontalAlignment.Right };
                Grid.SetColumn(elapsedText, 1);
                headLine.Children.Add(elapsedText);
                card.Children.Add(headLine);
                card.Children.Add(Bar(ordered > 0 ? (double)done / ordered : 0, allDone ? Good : Busy, 16));
                // K2: the ore the stalled parts still lack (empty when nothing is short).
                if (book.OreShortText.Length > 0)
                    card.Children.Add(new TextBlock
                    {
                        Text = Tr.T("orders.oreShort", book.OreShortText), FontSize = 15, Foreground = Bad,
                        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0),
                    });
                foreach (var order in orders) card.Children.Add(OrderRow(order));
            }

            if (offset.Y > 0) Dispatcher.UIThread.Post(() => scroll.Offset = offset, DispatcherPriority.Background);
        }
        catch (Exception e)
        {
            PluginLog.Error("Planner window redraw failed: " + e);
            timer?.Stop();
        }
    }

    /// <summary>One ordered part: position, name, progress bar, done / ordered, status; under it what each crafter still has.</summary>
    private static Control OrderRow(OrderLine order)
    {
        var (label, brush) = order.State switch
        {
            OrderState.Done => (Tr.T("state.done"), Good),
            OrderState.Crafting => (Tr.T("state.crafting"), Busy),
            OrderState.Queued => (Tr.T("state.queued"), Warn),
            OrderState.WaitingForCrafter => (Tr.T("state.waitCrafter"), Warn),
            OrderState.Next => (Tr.T("state.next"), Dim),
            OrderState.NoProgress => (Tr.T("state.noProgress"), Bad),
            _ => (Tr.T("state.stopped"), Dim),
        };

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("30,230,170,140,*"), Margin = new Thickness(0, 5, 0, 0) };
        void Cell(Control control, int column)
        {
            Grid.SetColumn(control, column);
            row.Children.Add(control);
        }
        Cell(new TextBlock { Text = order.Position + ".", FontSize = 15, Foreground = Dim, VerticalAlignment = VerticalAlignment.Center }, 0);
        Cell(new TextBlock
        {
            Text = order.Item, FontSize = 15, Foreground = order.State == OrderState.Done ? Good : Brushes.White,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        }, 1);
        Cell(Bar(order.Ordered > 0 ? (double)order.Done / order.Ordered : 0, order.State == OrderState.Done ? Good : brush, 10), 2);
        Cell(new TextBlock
        {
            Text = $"{N(order.Done)} / {N(order.Ordered)}", FontSize = 15, Foreground = Brushes.White,
            TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0),
        }, 3);
        Cell(new TextBlock { Text = label, FontSize = 15, Foreground = brush, VerticalAlignment = VerticalAlignment.Center }, 4);

        var box = new StackPanel { Spacing = 1 };
        box.Children.Add(row);
        var detail = string.Join("   ", new[] { order.Detail, order.Note }.Where(t => !string.IsNullOrEmpty(t)));
        if (order.Waiting > 0) detail = (detail.Length > 0 ? detail + "   " : "") + Tr.T("orders.notQueued", N(order.Waiting));
        if (detail.Length > 0)
            box.Children.Add(new TextBlock
            {
                Text = detail, FontSize = 13, Foreground = Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(34, 0, 0, 0),
            });
        return box;
    }

    /// <summary>A flat progress bar: a dark track with a coloured fill of the given fraction (0..1).</summary>
    private static Control Bar(double fraction, IBrush fill, double height)
    {
        fraction = Math.Max(0, Math.Min(1, fraction));
        var bar = new Grid { Height = height, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 12, 2) };
        bar.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(fraction, GridUnitType.Star)));
        bar.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1 - fraction, GridUnitType.Star)));
        var back = new Border { Background = Track, CornerRadius = new CornerRadius(height / 2) };
        Grid.SetColumnSpan(back, 2);
        bar.Children.Add(back);
        bar.Children.Add(new Border { Background = fill, CornerRadius = new CornerRadius(height / 2) });
        return bar;
    }

    /// <summary>One build list line: name, [-] count [+] [X]. Shift and Ctrl give the bigger steps.</summary>
    private StackPanel ListRow(PlannedEntry entry, PlanView view)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 1, 0, 1) };
        row.Children.Add(new TextBlock
        {
            Text = entry.Name, Width = 380, FontSize = 15, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        // A blueprint's lines are the blueprint: no -, + or X per line (Lone 2026-11-20); its heading's X removes it whole.
        row.Children.Add(entry.Project ? new Border { Width = 26 } : StepButton("-", Tr.T("tip.minus"), entry, -1));
        row.Children.Add(new TextBlock
        {
            Text = entry.Count.ToString("N0"), Width = 52, FontSize = 15, Foreground = Brushes.White,
            TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        if (!entry.Project)
        {
            row.Children.Add(StepButton("+", Tr.T("tip.plus"), entry, +1));
            row.Children.Add(StepButton("X", Tr.T("tip.remove"), entry, 0));
        }
        // M3: blocks of this line that "Order missing" leaves waiting for ore (a blueprint held as a whole says it once, above).
        if (view != null && view.WaitingLines.TryGetValue(entry.Key, out var waiting) && waiting > 0)
            row.Children.Add(new TextBlock
            {
                Text = Tr.T("list.waits", N(waiting)), FontSize = 13, Foreground = Bad, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
            });
        return row;
    }

    private Button StepButton(string text, string tip, PlannedEntry entry, int sign)
    {
        var button = new Button
        {
            Content = text, Width = 26, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), FontSize = 13,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(button, SmallTip(tip));
        button.Click += (_, _) =>
        {
            try
            {
                if (shown is not { } plan) return;
                if (sign == 0) plan.List.Remove(entry.Key);
                else
                {
                    var (shift, ctrl, alt) = GPick.Modifiers();
                    plan.List.Change(entry.Key, sign * PlanLimits.Step(entry.Armor, shift, ctrl, alt));
                }
                plan.Refresh(); // the checks follow the new list (quick clicks: one check)
                lastDrawn = null;
                Dispatcher.UIThread.Post(Redraw, DispatcherPriority.Background); // the row is rebuilt after its click, not inside it
            }
            catch (Exception e) { PluginLog.Error("Planner list button failed: " + e); }
        };
        return button;
    }

    private static string N(long value) => value.ToString("N0");

    /// <summary>A titled box in the scrolling list; the returned panel takes the rows. The hint explains what the box shows.</summary>
    private StackPanel Card(string title, string hint = null)
    {
        var inner = new StackPanel { Spacing = 3 };
        inner.Children.Add(new TextBlock { Text = title, FontSize = 18, Foreground = Head, FontWeight = FontWeight.Bold });
        if (!string.IsNullOrEmpty(hint))
            inner.Children.Add(new TextBlock { Text = hint, FontSize = 13, Foreground = Dim, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3) });
        content.Children.Add(new Border
        {
            Child = inner, Margin = new Thickness(0, 4, 0, 4), Padding = new Thickness(12, 8, 12, 10),
            CornerRadius = new CornerRadius(6), Background = CardBack, BorderBrush = CardEdge, BorderThickness = new Thickness(1),
        });
        return inner;
    }

    /// <summary>Tooltips are short hints in a small font, so they never cover much of the window.</summary>
    private static TextBlock SmallTip(string text)
        => new() { Text = text, FontSize = 13, MaxWidth = 320, TextWrapping = TextWrapping.Wrap };

    private static void Line(Panel panel, string text, IBrush brush)
        => panel.Children.Add(new TextBlock { Text = text, FontSize = 15, Foreground = brush, TextWrapping = TextWrapping.Wrap });

    private static StackPanel Row(IBrush brush, params (string Text, double Width)[] cells)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < cells.Length; i++)
            row.Children.Add(new TextBlock
            {
                Text = cells[i].Text, Width = cells[i].Width, FontSize = 15, Foreground = brush,
                TextAlignment = i == 0 || cells[i].Width > 200 ? TextAlignment.Left : TextAlignment.Right,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 10, 0),
            });
        return row;
    }
}
