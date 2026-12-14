using System.Diagnostics;
using SkiaSharp;
using TaskbarLyrics;
using static HaloBattery.Host.Surfaces.NativeSurfaceInterop;

namespace HaloBattery.Host.Surfaces;

internal sealed partial class NativeSkiaMenu
{
    sealed partial class Level(NativeSkiaMenu owner) : NativeSkiaSurface(owner.Post)
    {
        const float ButtonWidth = 28, StepInset = 8;
        readonly record struct Row(float Top, float Height)
        {
            internal float Bottom => Top + Height;
        }

        sealed record Caption(string Text, LabelScroll Motion, float Baseline, bool Title)
        {
            public float Offset;
        }
        readonly List<Caption> moving = [];
        SmoothInk? headerInk;
        // Moving labels already have 4x supersampled ink. Keep the rest of
        // the menu at physical resolution while the header is ticking.
        protected override int MaxRasterScale => moving.Count == 0 ? base.MaxRasterScale : 1;

        readonly List<Row> rows = [];
        readonly SKTypeface textFace = SKTypeface.FromFamilyName(
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Segoe UI Variable Text" : "Segoe UI",
            SKFontStyle.Normal);
        readonly SKTypeface titleFace = SKTypeface.FromFamilyName(
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Segoe UI Variable Text" : "Segoe UI",
            SKFontStyleWeight.SemiBold, SKFontStyleWidth.Normal, SKFontStyleSlant.Upright);
        readonly SKTypeface detailFace = SKTypeface.FromFamilyName(
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Segoe UI Variable Small" : "Segoe UI",
            SKFontStyle.Normal);
        readonly SKTypeface icons = SKTypeface.FromFamilyName(
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Segoe Fluent Icons" : "Segoe MDL2 Assets",
            SKFontStyle.Normal);
        readonly SKPaint paint = new() { IsAntialias = true };
        float line, width, height, valueWidth, scrollOffset, viewportHeight;
        float column, titleLine, detailLine;
        protected override bool FixedOverlayGeometry => true;
        protected override SKColor SurfaceFill => AcrylicEnabled ? SKColors.Transparent
            : Light ? new SKColor(243, 243, 243) : new SKColor(32, 32, 32);
        int selectedStep;
        SKPicture? labels;
        (int Width, int Height, float Scale, int Samples, float Scroll, bool Light) labelKey;
        int refreshCount;
        double refreshTotal, refreshMax;
        bool disposed;

        internal IReadOnlyList<MenuEntry> Entries { get; private set; } = [];
        internal RECT Target { get; private set; }
        internal int? Selected { get; private set; }
        internal int? ChildRow { get; set; }
        internal float LayoutScale { get; private set; }
        internal int Width => (int)Math.Round(width * LayoutScale);
        internal int Height => (int)Math.Round(height * LayoutScale);
        internal float RowTop(int row) => rows[row].Top - scrollOffset;
        float StepEnd => width - StepInset;
        float StepStart => StepEnd - 2 * ButtonWidth - valueWidth;
        float Measure(string text) => NativeMenuTextLayout.Measure(text, textFace, 13);
        float MeasureTitle(string text) => NativeMenuTextLayout.Measure(text, titleFace, 13);
        float MeasureDetail(string text) => NativeMenuTextLayout.Measure(text, detailFace, 11);
        float MeasureGlyph(string glyph, float size) =>
            NativeMenuTextLayout.Measure(glyph, icons, size, "Segoe MDL2 Assets");

        internal void Replace(IReadOnlyList<MenuEntry> entries, float scale)
        {
            Entries = entries;
            Selected = ChildRow = null;
            selectedStep = 0;
            scrollOffset = 0;
            Relayout(scale);
        }

        internal void Relayout(float scale)
        {
            ClearLabels();
            LayoutScale = scale;
            line = NativeMenuTextLayout.LineHeight(textFace, 13);
            column = Entries.Any(e => e.Checked) ? 24 : 6;
            titleLine = NativeMenuTextLayout.LineHeight(titleFace, 13);
            detailLine = NativeMenuTextLayout.LineHeight(detailFace, 11);
            valueWidth = 34;
            foreach (var entry in Entries)
                if (entry.Value != null) valueWidth = Math.Max(valueWidth, Measure(entry.Value()) + 6);

            float padding = 8 + 8 + column + 10, body = 0;
            foreach (var entry in Entries)
            {
                // Only commands determine menu width. Media captions scroll inside it.
                if (entry.IsHeader || entry.IsSeparator) continue;
                float extra = 0;
                if (entry.Children is { Count: > 0 })
                    extra = NativeMenuVisualContract.ChildWidthReservation(
                        MeasureGlyph(NativeMenuVisualContract.ChevronGlyph, NativeMenuVisualContract.ChevronSize));
                if (entry.Value != null) extra = 16 + 2 * ButtonWidth + valueWidth;
                body = Math.Max(body, Measure(entry.Header) + extra);
            }

            float minimum = owner.levels.Count == 0 || owner.levels[0] == this ? 180 : 96;
            width = MathF.Ceiling(Math.Min(Math.Max(minimum, padding + body), owner.work.Width / scale) * scale) / scale;
            float y = 4;
            rows.Clear();
            moving.Clear();
            headerInk?.Clear();
            foreach (var entry in Entries)
            {
                if (entry.IsHeader)
                {
                    float available = Math.Max(1, width - padding);
                    AddCaption(entry.Header, titleFace, 13, y + 8, available, true);
                    if (entry.Detail.Length != 0)
                        AddCaption(entry.Detail, detailFace, 11, y + 16 + titleLine, available, false);
                    float h = 8 + titleLine + (entry.Detail.Length > 0 ? 8 + detailLine : 0) + 16 + 1 / scale;
                    rows.Add(new(y, h));
                    y += h;
                    continue;
                }
                float rowHeight = entry.IsSeparator ? 8 + 1 / scale : line + 14;
                rows.Add(new(y, rowHeight));
                y += rowHeight;
            }
            height = MathF.Ceiling((y + 4) * scale) / scale;
        }

        void AddCaption(string text, SKTypeface face, float size, float top, float available, bool title)
        {
            var origin = NativeMenuTextLayout.Origin(face, size, 12 + column, top, LayoutScale);
            var motion = new LabelScroll(origin.X, size, available, NativeMenuTextLayout.Measure(text, face, size));
            if (motion.Period > 0) moving.Add(new(text, motion, origin.Y, title));
        }

        internal void TickHeader()
        {
            if (moving.Count == 0 || disposed || !IsVisible || IsClosing) return;
            if (AdvanceHeader(Stopwatch.GetElapsedTime(LastShowTicks).TotalSeconds)) Refresh();
        }

        internal bool AdvanceHeader(double age)
        {
            bool changed = false;
            foreach (var label in moving)
            {
                float next = label.Motion.Offset(age);
                if (MathF.Round(next * LayoutScale * 4) == MathF.Round(label.Offset * LayoutScale * 4)) continue;
                label.Offset = next;
                changed = true;
            }
            return changed;
        }

        internal void ShowPanel(RECT bounds, bool light, bool child)
        {
            Target = bounds;
            SetMotionDirection(owner.edge);
            SetWorkArea(owner.work);
            ShowAt(bounds.Left, bounds.Top, bounds.Width, bounds.Height, light, child);
        }

        internal void MovePanel(RECT bounds)
        {
            Target = bounds;
            SetMotionDirection(owner.edge);
            SetWorkArea(owner.work);
            RepositionAt(bounds.Left, bounds.Top, bounds.Width, bounds.Height, Light);
        }

        protected override void Draw(SKCanvas canvas, SKRect bounds, float scale)
        {
            viewportHeight = bounds.Height;
            scrollOffset = Math.Clamp(scrollOffset, 0, Math.Max(0, height - viewportHeight));
            int w = (int)Math.Round(bounds.Width * scale), h = (int)Math.Round(bounds.Height * scale);
            int samples = Math.Clamp((int)MathF.Round(canvas.TotalMatrix.ScaleX / scale), 1, 4);
            var key = (w, h, scale, samples, scrollOffset, Light);
            if (labels == null || labelKey != key)
            {
                ClearLabels();
                // Retain DirectWrite A8 masks rather than premultiplying text on
                // a transparent BGRA layer before blending it over the highlight.
                using var recorder = new SKPictureRecorder();
                var layer = recorder.BeginRecording(SKRect.Create(w * samples, h * samples));
                layer.Scale(scale * samples);
                using (NativeSurfaceText.BeginPhysicalPass(samples)) DrawLabels(layer, bounds, scale);
                labels = recorder.EndRecording();
                labelKey = key;
            }
            if ((Selected ?? ChildRow) is { } i)
            {
                var row = rows[i];
                canvas.Save();
                if (height > viewportHeight) canvas.ClipRect(new(0, 4, bounds.Right, bounds.Bottom - 4));
                canvas.Translate(0, -scrollOffset);
                paint.Color = NativeMenuVisualContract.Hover(Light);
                var hover = new SKRect(4, row.Top + 1, bounds.Right - 4, row.Bottom - 1);
                if (Entries[i].Value != null && selectedStep != 0)
                {
                    hover.Left = selectedStep < 0 ? StepStart : StepEnd - ButtonWidth;
                    hover.Right = hover.Left + ButtonWidth;
                    hover.Inflate(0, -2);
                }
                canvas.DrawRoundRect(hover, 4, 4, paint);
                canvas.Restore();
            }
            canvas.Save();
            canvas.ResetMatrix();
            canvas.DrawPicture(labels);
            canvas.Restore();
            if (moving.Count == 0) return;
            canvas.Save();
            if (height > viewportHeight) canvas.ClipRect(new(0, 4, bounds.Right, bounds.Bottom - 4));
            canvas.Translate(0, -scrollOffset);
            headerInk ??= new();
            foreach (var label in moving)
                label.Motion.Draw(canvas, headerInk, label.Text, label.Title ? titleFace : detailFace,
                    label.Baseline, label.Offset, label.Title ? NativeMenuVisualContract.Foreground(Light)
                    : NativeMenuVisualContract.Muted(Light), paint, scale);
            canvas.Restore();
        }

        void ClearLabels()
        {
            labels?.Dispose();
            labels = null;
        }

        void DrawLabels(SKCanvas canvas, SKRect bounds, float scale)
        {
            canvas.Save();
            if (height > viewportHeight) canvas.ClipRect(new(0, 4, bounds.Right, bounds.Bottom - 4));
            canvas.Translate(0, -scrollOffset);
            var foreground = NativeMenuVisualContract.Foreground(Light);
            var muted = NativeMenuVisualContract.Muted(Light);
            float left = 12 + column, right = bounds.Right - 14;
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.Bottom < scrollOffset || row.Top >= scrollOffset + viewportHeight) continue;
                var entry = Entries[i];
                if (entry.IsHeader)
                {
                    float available = width - 26 - column;
                    if (MeasureTitle(entry.Header) <= available)
                    {
                        var pt = NativeMenuTextLayout.Origin(titleFace, 13, left, row.Top + 8, LayoutScale);
                        NativeSurfaceText.Draw(canvas, entry.Header, titleFace, 13, pt.X, pt.Y, foreground);
                    }
                    if (entry.Detail.Length > 0 && MeasureDetail(entry.Detail) <= available)
                    {
                        var pt = NativeMenuTextLayout.Origin(detailFace, 11, left, row.Top + 16 + titleLine, LayoutScale);
                        NativeSurfaceText.Draw(canvas, entry.Detail, detailFace, 11, pt.X, pt.Y, muted);
                    }
                    paint.Color = NativeMenuVisualContract.Contour;
                    canvas.DrawRect(12, row.Bottom - 4 - 1 / scale, bounds.Width - 24, 1 / scale, paint);
                    continue;
                }
                if (entry.IsSeparator)
                {
                    paint.Color = NativeMenuVisualContract.Contour;
                    canvas.DrawRect(12, row.Top + 4, bounds.Width - 24, 1 / scale, paint);
                    continue;
                }

                var color = entry.Enabled ? foreground : muted;
                float labelEnd = right;
                if (entry.Checked)
                {
                    const float size = NativeMenuVisualContract.CheckSize;
                    const string glyph = NativeMenuVisualContract.CheckGlyph;
                    Glyph(canvas, row, glyph, size, 24 - MeasureGlyph(glyph, size) / 2, color);
                }
                if (entry.Children is { Count: > 0 })
                {
                    const float size = NativeMenuVisualContract.ChevronSize;
                    const string glyph = NativeMenuVisualContract.ChevronGlyph;
                    float glyphWidth = MeasureGlyph(glyph, size);
                    Glyph(canvas, row, glyph, size, right - glyphWidth, muted);
                    labelEnd -= glyphWidth + 4;
                }
                if (entry.Value != null)
                {
                    string value = entry.Value();
                    Glyph(canvas, row, "\uE738", 11, StepStart + (ButtonWidth - MeasureGlyph("\uE738", 11)) / 2, color);
                    Glyph(canvas, row, "\uE710", 11, StepEnd - (ButtonWidth + MeasureGlyph("\uE710", 11)) / 2, color);
                    Text(canvas, row, value, (StepStart + StepEnd - Measure(value)) / 2, muted);
                    labelEnd = StepStart - 4;
                }
                canvas.Save();
                canvas.ClipRect(new(left - 1, row.Top, labelEnd + 1, row.Bottom));
                Text(canvas, row, entry.Header, left, color);
                canvas.Restore();
            }
            canvas.Restore();
            if (height > viewportHeight)
            {
                float track = Math.Max(0, viewportHeight - 16);
                float thumb = Math.Min(track, Math.Max(18, track * viewportHeight / height));
                float y = 8 + (track - thumb) * scrollOffset / (height - viewportHeight);
                paint.Color = Light ? new SKColor(0, 0, 0, 90) : new SKColor(255, 255, 255, 100);
                canvas.DrawRoundRect(new SKRect(bounds.Right - 5, y, bounds.Right - 3, y + thumb), 1, 1, paint);
            }
        }

        void Text(SKCanvas canvas, Row row, string text, float x, SKColor color)
        {
            var origin = NativeMenuTextLayout.Origin(textFace, 13, x, row.Top + (row.Height - line) / 2, LayoutScale);
            NativeSurfaceText.Draw(canvas, text, textFace, 13, origin.X, origin.Y, color);
        }

        void Glyph(SKCanvas canvas, Row row, string glyph, float size, float x, SKColor color)
        {
            float top = row.Top + (row.Height - NativeMenuTextLayout.LineHeight(icons, size)) / 2;
            var origin = NativeMenuTextLayout.Origin(icons, size, x, top, LayoutScale);
            NativeSurfaceText.Draw(canvas, glyph, icons, size, origin.X, origin.Y, color, "Segoe MDL2 Assets");
        }

        bool Selectable(int i) => Entries[i].Enabled && !Entries[i].IsSeparator && !Entries[i].IsHeader;

        internal int? Hit(float x, float y)
        {
            if (x < 4 || x >= width - 4 || y < 4 || y >= viewportHeight - 4) return null;
            y += scrollOffset;
            for (int i = 0; i < rows.Count; i++)
                if (y >= rows[i].Top && y < rows[i].Bottom && Selectable(i)) return i;
            return null;
        }

        internal int StepAt(int? index, float x)
        {
            if (index is not { } i || Entries[i].Value == null) return 0;
            if (x >= StepStart && x < StepStart + ButtonWidth) return -1;
            if (x >= StepEnd - ButtonWidth && x < StepEnd) return 1;
            return 0;
        }

        internal void Select(int? row, bool ensureVisible = false, int step = 0)
        {
            if (ensureVisible && row is { } index) EnsureRowVisible(index);
            if (Selected == row && selectedStep == step) return;
            Selected = row;
            selectedStep = step;
            Refresh();
        }

        internal void MoveSelection(int direction)
        {
            int index = Selected ?? (direction > 0 ? -1 : Entries.Count);
            for (int i = 0; i < Entries.Count; i++)
            {
                index = (index + direction + Entries.Count) % Entries.Count;
                if (Selectable(index)) { Select(index, true); return; }
            }
        }

        internal void SelectBoundary(bool last)
        {
            Selected = null;
            MoveSelection(last ? -1 : 1);
        }

        internal void MovePage(int direction)
        {
            int count = Math.Max(1, (int)(viewportHeight / (line + 14)) - 1);
            int index = Selected ?? (direction > 0 ? -1 : Entries.Count);
            int? target = null;
            while (count > 0)
            {
                index += direction;
                if (index < 0 || index >= Entries.Count) break;
                if (Selectable(index)) { target = index; count--; }
            }
            if (target != null) Select(target, true);
        }

        internal void EnsureRowVisible(int index)
        {
            if (viewportHeight <= 0) return;
            var row = rows[index];
            SetScroll(NativeMenuScroll.EnsureVisible(scrollOffset, viewportHeight, height, row.Top, row.Bottom));
        }

        void SetScroll(float value)
        {
            value = Math.Clamp(value, 0, Math.Max(0, height - viewportHeight));
            if (Math.Abs(value - scrollOffset) < .01f) return;
            scrollOffset = value;
            owner.CancelHover();
            owner.CloseDescendants(this, false);
            Refresh();
        }

        protected override void OnMouseWheel(int delta)
        {
            if (delta == 0 || !GetCursorPos(out var point)) return;
            // Windows can send the wheel to the keyboard-focused ancestor.
            var target = owner.PointerWindow(point.X, point.Y) ?? this;
            var bounds = Bounds(target.Handle);
            int? row = target.Hit((point.X - bounds.Left) / target.Scale, (point.Y - bounds.Top) / target.Scale);
            if (row is { } i && target.Entries[i].Value != null)
                owner.Activate(target, i, Math.Sign(delta));
            else
            {
                target.SetScroll(target.scrollOffset - delta / 120f * (target.line + 14) * 3);
                owner.PointerActivity();
            }
        }

        protected override void OnMouseMove(float x, float y) => owner.PointerActivity();
        protected override void OnMouseLeave() => owner.PointerActivity();
        protected override void OnMouseUp(float x, float y)
        {
            if (Hit(x, y) is { } row) owner.Activate(this, row, StepAt(row, x));
        }

        internal void Refresh(bool valueChanged = false)
        {
            if (valueChanged) ClearLabels();
            if (!Diag.Enabled) { Invalidate(); return; }
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            Invalidate();
            double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            refreshCount++;
            refreshTotal += elapsed;
            refreshMax = Math.Max(refreshMax, elapsed);
        }
        // Keep the hover deadline on the UI dispatcher, independent of
        // which HWND (acrylic or transparent content) receives the pointer.
        System.Threading.Timer? hoverTimer;
        internal void BeginHoverTimer(uint milliseconds)
        {
            hoverTimer ??= new(_ => owner.Post(() => { if (!disposed) owner.FireHover(this); }));
            hoverTimer.Change(Math.Max(1u, milliseconds), uint.MaxValue);
        }
        internal void CancelHoverTimer()
        {
            hoverTimer?.Dispose();
            hoverTimer = null;
        }

        protected override void OnKeyDown(uint key) => owner.Key(key);
        protected override void OnDismissed()
        {
            CancelHoverTimer();
            if (Diag.Enabled && FirstFrameTicks > 0)
            {
                double firstMs = System.Diagnostics.Stopwatch.GetElapsedTime(LastShowTicks, FirstFrameTicks).TotalMilliseconds;
                Diag.Write($"Menu rows={rows.Count} firstFrame={firstMs:F2}ms refreshes={refreshCount} mean={refreshTotal/Math.Max(1,refreshCount):F2}ms peak={refreshMax:F2}ms {MotionSummary}");
            }
        }
        protected override void OnCloseRequested() => owner.Hide();
        protected override void OnDpiChanged() => owner.RelayoutForDpi();

        public override void Dispose()
        {
            if (disposed) return;
            disposed = true;
            CancelHoverTimer();
            base.Dispose();
            headerInk?.Dispose();
            ClearLabels();
            textFace.Dispose();
            titleFace.Dispose();
            detailFace.Dispose();
            icons.Dispose();
            paint.Dispose();
        }
    }
}
