using SkiaSharp;

namespace LyricPulse.Rendering.Host;

public enum OffscreenSurfaceSlot
{
    Bulge = 0,
    MotionBlur = 1,
    Scratch = 2
}

/// <summary>
/// 64px-bucketed physical-pixel premultiplied <see cref="SKSurface"/> pool with automatic
/// GPU <see cref="GRContext"/> handle-change / abandonment purging for sleep/wake and TDR resilience.
/// </summary>
public sealed class OffscreenSurfacePool : IDisposable
{
    public const int BucketStepPx = 64;
    public const int MinSurfaceDimensionPx = 64;
    public const int MaxSurfaceDimensionPx = 4096;
    public const int MaxOversizeSlackPx = 256;

    private readonly PooledSlot[] _slots = new PooledSlot[3];
    private nint _lastGrContextHandle;
    private bool _gpuOffscreenUnsupported;
    private int _purgeCount;
    private bool _disposed;

    public int PurgeCount => _purgeCount;

    internal bool HasGpuSurfaces
    {
        get
        {
            for (var i = 0; i < _slots.Length; i++)
            {
                if (_slots[i].Surface is not null && _slots[i].IsGpuSurface)
                {
                    return true;
                }
            }

            return false;
        }
    }

    public static int ComputeBucketSizePx(int requiredPx)
    {
        var clamped = LayoutMath.Clamp(requiredPx, 1, MaxSurfaceDimensionPx);
        var rounded = ((clamped + BucketStepPx - 1) / BucketStepPx) * BucketStepPx;
        return LayoutMath.Clamp(rounded, MinSurfaceDimensionPx, MaxSurfaceDimensionPx);
    }

    /// <summary>
    /// Validates the active <see cref="GRContext"/> handle and purges pooled GPU surfaces immediately
    /// if the context changed (monitor sleep/wake, GPU TDR, or backend switch).
    /// </summary>
    public bool EnsureContextCurrent(GRContext? grContext) =>
        EnsureContextHandleCurrent(grContext?.Handle ?? 0, grContext is not null && grContext.IsAbandoned);

    internal bool EnsureContextHandleCurrent(nint currentHandle, bool isAbandoned)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (isAbandoned || currentHandle != _lastGrContextHandle)
        {
            ReleaseAllSurfaces();
            _lastGrContextHandle = isAbandoned ? 0 : currentHandle;
            _gpuOffscreenUnsupported = false;
            _purgeCount++;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Rents (or lazily allocates) a 64px-bucketed premultiplied <see cref="SKSurface"/>
    /// sized in physical pixels for the requested slot. Caller must NOT dispose the returned surface.
    /// </summary>
    public SKSurface RentSurface(
        OffscreenSurfaceSlot slotKind,
        GRContext? grContext,
        int requiredWidthPx,
        int requiredHeightPx)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var index = (int)slotKind;
        var bucketW = ComputeBucketSizePx(requiredWidthPx);
        var bucketH = ComputeBucketSizePx(requiredHeightPx);
        var wantsGpu = grContext is not null && !grContext.IsAbandoned && !_gpuOffscreenUnsupported;
        ref var slot = ref _slots[index];

        var canReuse = slot.Surface is not null &&
                       slot.IsGpuSurface == wantsGpu &&
                       slot.WidthPx >= requiredWidthPx &&
                       slot.HeightPx >= requiredHeightPx &&
                       slot.WidthPx <= bucketW + MaxOversizeSlackPx &&
                       slot.HeightPx <= bucketH + MaxOversizeSlackPx;

        if (canReuse)
        {
            return slot.Surface!;
        }

        slot.Dispose();

        var bgraInfo = new SKImageInfo(bucketW, bucketH, SKColorType.Bgra8888, SKAlphaType.Premul);
        SKSurface? surface = null;
        var isGpuSurface = false;
        if (wantsGpu)
        {
            surface = SKSurface.Create(grContext!, budgeted: true, bgraInfo);
            if (surface is null)
            {
                // WGL and strict GLES drivers on Windows 11 often require RGBA8888 FBO render targets.
                var rgbaInfo = new SKImageInfo(bucketW, bucketH, SKColorType.Rgba8888, SKAlphaType.Premul);
                surface = SKSurface.Create(grContext!, budgeted: true, rgbaInfo);
            }

            if (surface is not null)
            {
                isGpuSurface = true;
            }
            else
            {
                // Remember per-context GPU offscreen failure so we reuse CPU surfaces instead of thrashing every frame.
                _gpuOffscreenUnsupported = true;
            }
        }

        surface ??= SKSurface.Create(bgraInfo);

        if (surface is null)
        {
            throw new InvalidOperationException($"Failed to allocate offscreen SKSurface ({bucketW}x{bucketH}).");
        }

        slot = new PooledSlot(surface, bucketW, bucketH, isGpuSurface);
        return surface;
    }

    public (int WidthPx, int HeightPx) GetAllocatedSlotSize(OffscreenSurfaceSlot slotKind)
    {
        var slot = _slots[(int)slotKind];
        return (slot.WidthPx, slot.HeightPx);
    }

    internal bool IsSlotGpuBacked(OffscreenSurfaceSlot slotKind) => _slots[(int)slotKind].IsGpuSurface;

    public void ReleaseAllSurfaces()
    {
        for (var i = 0; i < _slots.Length; i++)
        {
            _slots[i].Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReleaseAllSurfaces();
    }

    private struct PooledSlot(SKSurface? surface, int widthPx, int heightPx, bool isGpuSurface) : IDisposable
    {
        public SKSurface? Surface = surface;
        public int WidthPx = widthPx;
        public int HeightPx = heightPx;
        public bool IsGpuSurface = isGpuSurface;

        public void Dispose()
        {
            Surface?.Dispose();
            Surface = null;
            WidthPx = 0;
            HeightPx = 0;
            IsGpuSurface = false;
        }
    }
}
