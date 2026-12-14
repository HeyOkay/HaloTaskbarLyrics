using TaskbarLyrics;
using SkiaSharp;

internal static class CoverageChecks
{
    internal static void Run()
    {
        using var paint=new SKPaint { IsAntialias=true,Color=SKColors.White,StrokeWidth=1.25f };
        using var outline=new SmoothOutline();
        using var ink=new SmoothInk();
        using var face=SKTypeface.FromFamilyName("Segoe UI");
        foreach(float scale in new[] {1f,1.25f,1.5f,1.75f,2f,2.25f,3f})
        {
            using var bm=new SKBitmap(128,128);
            using var c=new SKCanvas(bm);
            c.Clear(SKColors.Transparent);
            c.Translate(64,64);
            c.Scale(scale);
            const float radius=6.875f;
            outline.Draw(c,paint,radius);
            c.Flush();
            var pixels=bm.Pixels;
            double area=pixels.Sum(p=>p.Alpha/255.0);
            double expected=Math.Tau*radius*paint.StrokeWidth*scale*scale;
            if (Math.Abs(area-expected)>.05*expected || pixels.Count(p=>p.Alpha is >0 and <255)<30)
                throw new Exception($"Stroke coverage at {scale}: {area} vs {expected}");
            c.Clear(SKColors.Transparent);
            ink.Draw(c,"A-Я",face,14,-12,4,paint,scale);
            c.Flush();
            var first=bm.Pixels;
            if (first.Count(p=>p.Alpha is >0 and <255)<24) throw new Exception("Missing type coverage");
            c.Clear(SKColors.Transparent);
            ink.Draw(c,"A-Я",face,14,-12,4,paint,scale);
            c.Flush();
            if(!first.AsSpan().SequenceEqual(bm.Pixels))throw new Exception("Glyph cache changed pixels");
            // Both origins share a raster phase. Fractional layout must not
            // introduce a second filter pass over that cached image.
            c.Clear(SKColors.Transparent);
            ink.Draw(c,"A-Я",face,14,-12+.1f/scale,4+.1f/scale,paint,scale);
            c.Flush();
            if(!first.AsSpan().SequenceEqual(bm.Pixels))throw new Exception($"Double filtering at {scale}");
            c.Clear(SKColors.Transparent);
            using var gradient=SKShader.CreateLinearGradient(new(-18,0),new(18,0),
                [SKColors.Red,SKColors.Red,SKColors.Blue,SKColors.Blue],[0f,.49f,.51f,1f],SKShaderTileMode.Clamp);
            paint.Shader=gradient;
            ink.Draw(c,"H-Н—H",face,12,-18,4,paint,scale);
            c.Flush();
            int left=0,right=0,wrong=0;
            for(int y=0;y<128;y++) for(int x=0;x<128;x++)
            {
                var p=bm.GetPixel(x,y);
                if(p.Alpha<32 || Math.Abs(x-64)<2)continue;
                if((x<64)!=(p.Red>p.Blue))wrong++;
                else if(x<64)left++;else right++;
            }
            if(left==0 || right==0 || wrong>0)
                throw new Exception($"Fill coordinates at {scale}: {left} red, {right} blue, {wrong} misplaced");
            paint.Shader=null;
            using var mask=new LyricMask("A-Я — Halo",face,15,scale,110*scale,true);
            c.Clear(SKColors.Transparent);
            c.ResetMatrix();
            mask.Draw(c,0,64,paint);
            c.Flush();
            if (bm.Pixels.Count(p=>p.Alpha is >0 and <255)<36) throw new Exception("Missing widget coverage");
            using var active=new LyricMask("A-Я—H",face,12,scale,120*scale,true);
            foreach (bool individual in new[]{false,true})
            {
                c.Clear(SKColors.Transparent);
                c.Translate(64,64);
                paint.Shader=gradient;
                if(individual) active.Letters(c,-18,0,paint,paint,1150,false,1);
                else active.Draw(c,-18,0,paint);
                paint.Shader=null;
                c.ResetMatrix();
                c.Flush();
                int before=0,after=0;
                for(int y=0;y<128;y++) for(int x=0;x<128;x++)
                {
                    var p=bm.GetPixel(x,y);
                    if(p.Alpha<32 || Math.Abs(x-64)<2)continue;
                    if ((x<64)!=(p.Red>p.Blue)) throw new Exception($"Widget fill at {x}, scale {scale}, atlas {individual}");
                    if(x<64)before++;else after++;
                }
                if (before==0 || after==0) throw new Exception("Both sides of the gradient must be visible");
            }
        }
        Console.WriteLine("OK native ring area, grayscale type, cached glyphs and lyric masks at 100–300% DPI");
    }
}
