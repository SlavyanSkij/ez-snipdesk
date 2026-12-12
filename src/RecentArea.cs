using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed class RecentArea
{
    private readonly Dictionary<string, Rectangle> displays;
    public Rectangle Bounds { get; private set; }

    public RecentArea(Rectangle bounds, Screen[] screens)
        : this(bounds, screens.ToDictionary(screen => screen.DeviceName, screen => screen.Bounds))
    {
    }

    internal RecentArea(Rectangle bounds, IDictionary<string, Rectangle> screens)
    {
        Bounds = bounds;
        displays = IntersectingDisplays(screens);
    }

    public bool Matches(Screen[] screens)
    {
        return Matches(screens.ToDictionary(screen => screen.DeviceName, screen => screen.Bounds));
    }

    internal bool Matches(IDictionary<string, Rectangle> screens)
    {
        var current = IntersectingDisplays(screens);
        return displays.Count > 0 && current.Count == displays.Count && displays.All(display =>
        {
            Rectangle bounds;
            return current.TryGetValue(display.Key, out bounds) && bounds == display.Value;
        });
    }

    private Dictionary<string, Rectangle> IntersectingDisplays(IDictionary<string, Rectangle> screens)
    {
        return screens.Where(screen => screen.Value.IntersectsWith(Bounds))
            .ToDictionary(screen => screen.Key, screen => screen.Value);
    }
}
