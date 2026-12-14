using HaloBattery.Host.Surfaces;
using SkiaSharp;

namespace TaskbarLyrics;

// Only supersample ink. The full acrylic surface and the glow layers keep
// their physical resolution. Alpha8 allows changing colours without rerasterizing.
internal sealed partial class SmoothInk : IDisposable
{
    const int Factor = 4;
    readonly record struct Key(SKTypeface Face, string Text, float Size, float Density, int PhaseX, int PhaseY);
    readonly Dictionary<Key, SKBitmap> masks = new();
    readonly Queue<Key> order = new();
    readonly SKPaint white = new() { IsAntialias=true, Color=SKColors.White };
    static readonly SKSamplingOptions linear = new(SKFilterMode.Linear);
    long memory;

    internal static SKBitmap Alpha(int width,int height) =>
        new(new SKImageInfo(width,height,SKColorType.Alpha8,SKAlphaType.Premul));

    internal static void Rasterize(SKBitmap output, Action<SKCanvas> draw)
    {
        using var high = Alpha(output.Width*Factor+2,output.Height*Factor+2);
        using var canvas = new SKCanvas(high);
        canvas.Clear(SKColors.Transparent);
        canvas.Translate(1,1);
        canvas.Scale(Factor);
        draw(canvas);
        canvas.Flush();
        Resolve(high,output);
    }

    // Subpixel integration with a one-sample skirt at both edges.
    // The filter sums to 32 per axis. Give the outer samples half the
    // previous weight to keep thin stems crisp at 100–125% scale.
    internal static unsafe void Resolve(SKBitmap source,SKBitmap target)
    {
        int pitch=source.RowBytes;
        byte* first=(byte*)source.GetPixels();
        byte* result=(byte*)target.GetPixels();
        static int Row(byte* p) => p[0]+7*(p[1]+p[4])+8*(p[2]+p[3])+p[5];
        for(int y=0;y<target.Height;y++)
        {
            byte* src=first+y*Factor*pitch;
            byte* dest=result+y*target.RowBytes;
            for(int x=0;x<target.Width;x++,src+=Factor)
            {
                int value=Row(src)+7*(Row(src+pitch)+Row(src+4*pitch))+
                    8*(Row(src+2*pitch)+Row(src+3*pitch))+Row(src+5*pitch);
                dest[x]=(byte)((value+512)>>10);
            }
        }
        target.NotifyPixelsChanged();
    }

    internal void Draw(SKCanvas canvas,string text,SKTypeface face,float size,float x,float y,
        SKPaint paint,float density)
    {
        if (text.Length==0) return;
        var matrix=canvas.TotalMatrix;
        if (paint.MaskFilter!=null || density<=0 || matrix.ScaleX<=0)
        {
            NativeSurfaceText.DrawBlob(canvas,text,face,size,x,y,paint);
            return;
        }
        float px=matrix.TransX+x*matrix.ScaleX;
        float py=matrix.TransY+y*matrix.ScaleY;
        int phase=(int)MathF.Round((px-MathF.Floor(px))*4);
        int phaseY=(int)MathF.Round((py-MathF.Floor(py))*4);
        var key=new Key(face,text,size,density,phase,phaseY);
        int pad=(int)MathF.Ceiling(size*density);
        if (!masks.TryGetValue(key,out var mask))
        {
            int width=(int)MathF.Ceiling(NativeSurfaceText.Measure(text,face,size,"Segoe UI")*density)+2*pad;
            if ((long)width*pad*3>524288)
            {
                NativeSurfaceText.DrawBlob(canvas,text,face,size,x,y,paint);
                return;
            }
            mask=Alpha(width,3*pad);
            Rasterize(mask, c=>{
                c.Translate(pad+phase*.25f,2*pad+phaseY*.25f);
                c.Scale(density);
                NativeSurfaceText.DrawBlob(c,text,face,size,0,0,white);
            });
            mask.SetImmutable();
            while(order.Count>=256 || memory+mask.ByteCount>8*1024*1024)
            {
                var old=order.Dequeue();
                var item=masks[old];
                memory-=item.ByteCount;
                item.Dispose();
                masks.Remove(old);
            }
            masks.Add(key,mask);
            order.Enqueue(key);
            memory+=mask.ByteCount;
        }
        // The quarter-pixel offset is already baked into the mask. At 1:1
        // align its origin to the physical pixel grid, otherwise bilinear
        // sampling softens it a second time. Zoomed glyphs still interpolate.
        bool oneToOne=MathF.Abs(matrix.ScaleX-density)<.00001f &&
            MathF.Abs(matrix.ScaleY-density)<.00001f && matrix.SkewX==0 && matrix.SkewY==0;
        float left=oneToOne ? (MathF.Floor(px)-pad-matrix.TransX)/density : x-(pad+phase*.25f)/density;
        float top=oneToOne ? (MathF.Floor(py)-2*pad-matrix.TransY)/density : y-(2*pad+phaseY*.25f)/density;
        var rect=SKRect.Create(left,top,mask.Width/density,mask.Height/density);
        Blit(canvas,mask,SKRect.Create(mask.Width,mask.Height),rect,paint);
    }

    // DrawBitmap maps a paint shader into the bitmap's source space.
    // A8 coverage must move with each glyph, but the karaoke gradient
    // must keep its original origin even for a cropped glyph atlas.
    internal static void Blit(SKCanvas canvas, SKBitmap mask, SKRect source, SKRect dest, SKPaint paint)
    {
        var fill=paint.Shader;
        if (fill==null)
        {
            canvas.DrawBitmap(mask,source,dest,linear,paint);
            return;
        }
        float sx=dest.Width/source.Width, sy=dest.Height/source.Height;
        var tx=SKMatrix.CreateScaleTranslation(sx,sy,dest.Left-source.Left*sx,dest.Top-source.Top*sy);
        using var coverage=mask.ToShader(SKShaderTileMode.Clamp,SKShaderTileMode.Clamp,linear,tx);
        using var combined=SKShader.CreateCompose(coverage,fill,SKBlendMode.SrcIn);
        paint.Shader=combined;
        try { canvas.DrawRect(dest,paint); }
        finally { paint.Shader=fill; }
    }

    internal void Clear()
    {
        foreach(var bitmap in masks.Values)bitmap.Dispose();
        masks.Clear();
        order.Clear();
        memory=0;
    }
    public void Dispose(){Clear();white.Dispose();}
}

// Keep the antialiasing grid stationary while the beat changes the radius.
// Only this small icon tile gets redrawn, regardless of the window size.
internal sealed partial class SmoothOutline : IDisposable
{
    SKBitmap? high, mask;
    SKCanvas? tile;
    readonly SKPaint pen = new() { IsAntialias=true, Style=SKPaintStyle.Stroke, Color=SKColors.White };
    (float Scale,float X,float Y,float Radius,float Stroke) last;

    internal void Draw(SKCanvas canvas, SKPaint paint, float radius, SKPath? glyph=null)
    {
        var matrix=canvas.TotalMatrix;
        float scale=matrix.ScaleX;
        float cx=matrix.TransX, cy=matrix.TransY;
        int half=(int)MathF.Ceiling((radius+paint.StrokeWidth)*scale+2);
        if (half<1 || half>256) return;
        if (mask==null || mask.Width<2*half)
        {
            tile?.Dispose(); high?.Dispose(); mask?.Dispose();
            int size=(2*half+15)&~15;
            mask=SmoothInk.Alpha(size,size);
            high=SmoothInk.Alpha(size*4+2,size*4+2);
            tile=new SKCanvas(high);
            last=default;
        }
        int left=(int)MathF.Floor(cx)-mask.Width/2, top=(int)MathF.Floor(cy)-mask.Height/2;
        var key=(scale,cx-left,cy-top,radius,paint.StrokeWidth);
        if (!key.Equals(last))
        {
            tile!.Clear(SKColors.Transparent);
            tile.Save();
            tile.Translate(1+4*(cx-left),1+4*(cy-top));
            tile.Scale(4*scale);
            pen.StrokeWidth=paint.StrokeWidth;
            if (glyph!=null) tile.DrawPath(glyph,pen);
            else tile.DrawCircle(0,0,radius,pen);
            tile.Restore();
            tile.Flush();
            SmoothInk.Resolve(high!,mask);
            last=key;
        }
        canvas.Save();
        canvas.ResetMatrix();
        canvas.DrawBitmap(mask,left,top,new SKSamplingOptions(SKFilterMode.Nearest),paint);
        canvas.Restore();
    }

    public void Dispose(){ tile?.Dispose();high?.Dispose();mask?.Dispose();pen.Dispose(); }
}
