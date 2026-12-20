using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Tessera.UI;

/// <summary>An area that accepts things dragged inside the program.</summary>
public class DropZone : Border
{
    /// <summary>Called while something hovers; returns whether it fits. The point is relative to this zone.</summary>
    public Func<object, Point, bool>? Over { get; set; }
    public Action<object, Point>? Dropped { get; set; }
    public Action? Left { get; set; }
}

public static class Drag
{
    /// <summary>Lets a control be dragged. A press without movement stays a normal click.</summary>
    public static void Enable(Control c, object item, string label, IShell shell)
    {
        if (Ui.Touch) return; // a finger scrolls; on phones things move through their menus
        Point? start = null;
        Border? ghost = null;
        DropZone? zone = null;
        void End() { zone?.Left?.Invoke(); if (ghost is not null) shell.DragLayer.Children.Remove(ghost); (start, ghost, zone) = (null, null, null); }
        c.AddHandler(InputElement.PointerPressedEvent, (_, e) => { if (e.GetCurrentPoint(c).Properties.IsLeftButtonPressed) start = e.GetPosition(shell.DragLayer); }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        c.AddHandler(InputElement.PointerMovedEvent, (_, e) =>
        {
            if (start is not { } s) return;
            var p = e.GetPosition(shell.DragLayer);
            if (ghost is null)
            {
                if (Math.Abs(p.X - s.X) + Math.Abs(p.Y - s.Y) < 7) return;
                ghost = new Border { Classes = { "popup" }, Padding = new(10, 5), Opacity = 0.9, IsHitTestVisible = false, MaxWidth = 260, Child = Ui.Text(label) };
                shell.DragLayer.Children.Add(ghost);
                e.Pointer.Capture(c);
            }
            Canvas.SetLeft(ghost, p.X + 10);
            Canvas.SetTop(ghost, p.Y + 8);
            var root = (Visual)TopLevel.GetTopLevel(c)!;
            var hit = (root as IInputElement)!.InputHitTest(e.GetPosition(root)) as Visual;
            DropZone? now = null;
            foreach (var z in hit?.GetSelfAndVisualAncestors().OfType<DropZone>() ?? []) if (z.Over?.Invoke(item, e.GetPosition(z)) == true) { now = z; break; }
            if (zone != now) zone?.Left?.Invoke();
            zone = now;
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        c.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            if (ghost is null) { start = null; return; }
            var target = zone;
            e.Handled = true;
            e.Pointer.Capture(null);
            End();
            target?.Dropped?.Invoke(item, e.GetPosition(target));
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        c.PointerCaptureLost += (_, e) => { if (ghost is not null && e.Pointer.Captured != c) End(); };
    }
}
