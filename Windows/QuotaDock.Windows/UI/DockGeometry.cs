namespace QuotaDock.Windows.UI;

public enum DockEdge { Top, Bottom, Left, Right }

// AppKit's y axis points up; these formulas mirror WidgetHost with Windows' y-down coordinates.
public static class DockGeometry
{
    public static Size LogicalSize(string shape) => shape switch {
        "pill" => new(152, 26), "rail" => new(48, 124), _ => new(280, 168)
    };
    public static Rectangle Clamp(Rectangle frame, Rectangle area) => new(
        Math.Clamp(frame.X, area.Left, Math.Max(area.Left, area.Right-frame.Width)),
        Math.Clamp(frame.Y, area.Top, Math.Max(area.Top, area.Bottom-frame.Height)), frame.Width, frame.Height);
    public static DockEdge Closest(Rectangle frame, Rectangle area) => new[] {
        (DockEdge.Top, Math.Abs(frame.Top-area.Top)), (DockEdge.Bottom, Math.Abs(frame.Bottom-area.Bottom)),
        (DockEdge.Left, Math.Abs(frame.Left-area.Left)), (DockEdge.Right, Math.Abs(frame.Right-area.Right))
    }.OrderBy(x => x.Item2).First().Item1;
    public static Rectangle Snap(Rectangle frame, Rectangle area, int threshold)
    {
        var x = frame.X; var y = frame.Y;
        if (frame.Left < area.Left+threshold) x = area.Left;
        else if (frame.Right > area.Right-threshold) x = area.Right-frame.Width;
        if (frame.Top < area.Top+threshold) y = area.Top;
        else if (frame.Bottom > area.Bottom-threshold) y = area.Bottom-frame.Height;
        return Clamp(new(x,y,frame.Width,frame.Height), area);
    }
    public static Rectangle Compact(Rectangle frame, Rectangle area, DockEdge edge, Size target, int threshold)
    {
        int x,y;
        if (edge is DockEdge.Top or DockEdge.Bottom) {
            var right = Math.Abs(frame.Right-area.Right)<=threshold;
            var left = Math.Abs(frame.Left-area.Left)<=threshold;
            x = right && !left ? area.Right-target.Width : frame.Left;
            y = edge==DockEdge.Top ? area.Top : area.Bottom-target.Height;
        } else {
            var top = Math.Abs(frame.Top-area.Top)<=threshold;
            var bottom = Math.Abs(frame.Bottom-area.Bottom)<=threshold;
            y = top && !bottom ? area.Top : bottom && !top ? area.Bottom-target.Height : frame.Top;
            x = edge==DockEdge.Left ? area.Left : area.Right-target.Width;
        }
        return Clamp(new(x,y,target.Width,target.Height),area);
    }
    public static Rectangle Expand(Rectangle frame, Rectangle area, Size target,float contactTolerance=2)
    {
        // Prefer actual contact to the nearest edge, like restingEdge in the Swift host.
        var edge = Math.Abs(frame.Bottom-area.Bottom)<=contactTolerance ? DockEdge.Bottom :
            Math.Abs(frame.Top-area.Top)<=contactTolerance ? DockEdge.Top : Math.Abs(frame.Left-area.Left)<=contactTolerance ? DockEdge.Left :
            Math.Abs(frame.Right-area.Right)<=contactTolerance ? DockEdge.Right : Closest(frame,area);
        return Clamp(new(edge==DockEdge.Right ? frame.Right-target.Width : frame.Left,
            edge==DockEdge.Bottom ? frame.Bottom-target.Height : frame.Top,target.Width,target.Height),area);
    }
    public static (string Shape,Rectangle Frame) SettleCompact(string shape,Rectangle frame,Rectangle area,Size pill,Size rail,int threshold)
    {
        frame=Clamp(frame,area);
        var edge=Closest(frame,area);
        var next=edge is DockEdge.Top or DockEdge.Bottom ? "pill":"rail";
        if(next!=shape)return(next,Compact(frame,area,edge,next=="pill"?pill:rail,threshold));
        var distance=edge switch {DockEdge.Top=>Math.Abs(frame.Top-area.Top),DockEdge.Bottom=>Math.Abs(frame.Bottom-area.Bottom),DockEdge.Left=>Math.Abs(frame.Left-area.Left),_=>Math.Abs(frame.Right-area.Right)};
        if(distance<=threshold)frame.Location=edge switch {DockEdge.Top=>new(frame.Left,area.Top),DockEdge.Bottom=>new(frame.Left,area.Bottom-frame.Height),DockEdge.Left=>new(area.Left,frame.Top),_=>new(area.Right-frame.Width,frame.Top)};
        return(next,frame);
    }
}
