using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Play;

internal sealed class PreviewIndex
{
    public const int Width = 176;
    public const int Height = 100;
    public const int Stride = Width * 3;
    public const int FrameSize = Stride * Height;
    public const int MaxFrames = 1050;

    private readonly List<(long Time, byte[] Pixels)> frames = [];
    private long displayedTime = -1;
    private BitmapSource? displayedFrame;

    public void Add(long time, byte[] pixels)
    {
        lock (frames)
        {
            if (frames.Count < MaxFrames && (frames.Count == 0 || frames[^1].Time < time))
                frames.Add((time, pixels));
        }
    }

    public BitmapSource? FindFrame(long time, long maxDistance)
    {
        (long Time, byte[] Pixels) entry;
        lock (frames)
        {
            if (frames.Count == 0)
                return null;

            int start = 0;
            int end = frames.Count;
            while (start < end)
            {
                int middle = start + (end - start) / 2;
                if (frames[middle].Time < time)
                    start = middle + 1;
                else
                    end = middle;
            }
            int position = Math.Min(start, frames.Count - 1);
            if (position > 0 && frames[position].Time > time)
            {
                long distanceToPrevious = time - frames[position - 1].Time;
                if (distanceToPrevious <= maxDistance)
                    position--;
            }
            entry = frames[position];
        }

        if (Math.Abs(entry.Time - time) > maxDistance)
            return null;
        if (entry.Time == displayedTime)
            return displayedFrame;

        displayedTime = entry.Time;
        displayedFrame = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgr24, null, entry.Pixels, Stride);
        displayedFrame.Freeze();
        return displayedFrame;
    }
}
