using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MediaPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace Play;

internal sealed class VideoSurface
{
    private readonly Image view;
    private readonly object frameGate = new();
    private readonly List<FrameBuffers> allocated = [];
    private FrameBuffers? active;
    private WriteableBitmap? bitmap;
    private bool framePending;
    private double pixelAspect = 1;

    public VideoSurface(Image view, MediaPlayer player)
    {
        this.view = view;
        player.SetVideoFormatCallbacks(SetFormat, null);
        player.SetVideoCallbacks(LockFrame, null, DisplayFrame);
        CompositionTarget.Rendering += PresentFrame;
    }

    // Call after stopping the player so native callbacks cannot access freed buffers.
    public void Clear(bool keepPicture = false)
    {
        lock (frameGate)
        {
            foreach (var frames in allocated)
                frames.Free();
            allocated.Clear();
            active = null;
            framePending = false;
        }
        if (!keepPicture)
        {
            pixelAspect = 1;
            bitmap = null;
            view.Source = null;
        }
    }

    public void SetPixelAspect(double aspect)
    {
        if (pixelAspect == aspect)
            return;

        pixelAspect = aspect;
        lock (frameGate)
        {
            if (active is { HasFrame: true })
                framePending = true;
        }
    }

    public void Detach()
    {
        CompositionTarget.Rendering -= PresentFrame;
        Clear();
    }

    private uint SetFormat(ref nint opaque, nint chroma, ref uint width, ref uint height, ref uint pitch, ref uint lines)
    {
        if (width == 0 || height == 0 || width > 16384 || height > 16384)
            return 0;

        pitch = (width * 4 + 31) & ~31u;
        lines = (height + 31) & ~31u;
        if ((ulong)pitch * lines > int.MaxValue - 31)
            return 0;

        FrameBuffers frames;
        try
        {
            frames = new FrameBuffers((int)width, (int)height, (int)pitch, (int)(pitch * lines));
        }
        catch (OutOfMemoryException)
        {
            return 0;
        }

        Marshal.WriteInt32(chroma, 0x32335652); // RV32, or BGR32 on little-endian Windows.
        opaque = GCHandle.ToIntPtr(frames.Handle);
        lock (frameGate)
        {
            allocated.Add(frames);
            active = frames;
            framePending = false;
        }
        return 1;
    }

    private static nint LockFrame(nint opaque, nint planes)
    {
        var frames = (FrameBuffers)GCHandle.FromIntPtr(opaque).Target!;
        Marshal.WriteIntPtr(planes, frames.Decode);
        return frames.Decode;
    }

    private void DisplayFrame(nint opaque, nint picture)
    {
        var frames = (FrameBuffers)GCHandle.FromIntPtr(opaque).Target!;
        lock (frameGate)
        {
            if (frames != active || picture != frames.Decode)
                return;
            (frames.Decode, frames.Display) = (frames.Display, frames.Decode);
            frames.HasFrame = true;
            framePending = true;
        }
    }

    private void PresentFrame(object? sender, EventArgs e)
    {
        if (!view.IsVisible || !Monitor.TryEnter(frameGate))
            return;

        try
        {
            if (!framePending || active is not { } frames)
                return;

            double dpiX = 96 / pixelAspect;
            if (bitmap is null || bitmap.PixelWidth != frames.Width || bitmap.PixelHeight != frames.Height ||
                Math.Abs(bitmap.DpiX - dpiX) > 0.01)
            {
                bitmap = new WriteableBitmap(frames.Width, frames.Height, dpiX, 96, PixelFormats.Bgr32, null);
                view.Source = bitmap;
            }

            if (!bitmap.TryLock(new Duration(TimeSpan.Zero)))
                return;

            // Keep only the latest frame, and never make the UI wait for the compositor.
            try
            {
                bitmap.WritePixels(new Int32Rect(0, 0, frames.Width, frames.Height),
                    frames.Display, frames.Size, frames.Pitch);
                framePending = false;
            }
            finally
            {
                bitmap.Unlock();
            }
        }
        finally
        {
            Monitor.Exit(frameGate);
        }
    }

    private sealed class FrameBuffers
    {
        private readonly nint first;
        private readonly nint second;

        public FrameBuffers(int width, int height, int pitch, int size)
        {
            Width = width;
            Height = height;
            Pitch = pitch;
            Size = size;
            first = Marshal.AllocHGlobal(size + 31);
            try
            {
                second = Marshal.AllocHGlobal(size + 31);
                Handle = GCHandle.Alloc(this);
            }
            catch
            {
                Marshal.FreeHGlobal(first);
                Marshal.FreeHGlobal(second);
                throw;
            }
            Decode = (first + 31) & ~(nint)31;
            Display = (second + 31) & ~(nint)31;
        }

        public int Width { get; }
        public int Height { get; }
        public int Pitch { get; }
        public int Size { get; }
        public GCHandle Handle { get; }
        public bool HasFrame { get; set; }
        public nint Decode { get; set; }
        public nint Display { get; set; }

        public void Free()
        {
            Marshal.FreeHGlobal(first);
            Marshal.FreeHGlobal(second);
            Handle.Free();
        }
    }
}
