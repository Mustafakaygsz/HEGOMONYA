using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

public partial class CountryLabelManager
{
    // One budget spans all countries and nested solvers in a rebuild. Geometry and
    // TMP remain on Unity's main thread; only complete, current results are applied.
    const double LayoutSliceMilliseconds = 2.0;
    const double InitialLayoutSliceMilliseconds = 8.0;

    sealed class LayoutWork
    {
        readonly CountryLabelManager owner;
        readonly int revision;
        readonly long sliceTicks;
        long deadline;
        public LayoutWork(CountryLabelManager owner)
        {
            this.owner = owner;
            revision = owner.ownershipRevision;
            sliceTicks = (long)(Stopwatch.Frequency * (owner.IsInitialBuildComplete
                ? LayoutSliceMilliseconds : InitialLayoutSliceMilliseconds) / 1000.0);
            RestartSlice();
        }
        public bool Cancelled => owner == null || owner.ownershipRevision != revision;
        public bool ShouldYield() => Stopwatch.GetTimestamp() >= deadline;
        public void RestartSlice() => deadline = Stopwatch.GetTimestamp() + sliceTicks;
    }

    sealed class LayoutResult<T> { public T Value; }
    struct InsetResult { public BinaryMask mask; public float[] distances; }
    struct AxisResult { public bool valid; public Vector2 center; public float angle, axisRatio, fillRatio; }
    struct ProjectionResult { public bool valid; public float minimum, maximum; }

    // Unity waits a frame for every yielded IEnumerator, even one that immediately
    // finishes. Drive nested pure solvers ourselves so only their real budget
    // checkpoints reach Unity's scheduler. Dispose unfinished iterators on stop.
    static IEnumerator RunLayoutWork(IEnumerator routine)
    {
        if (routine == null) yield break;
        var stack = new Stack<IEnumerator>();
        stack.Push(routine);
        try
        {
            while (stack.Count > 0)
            {
                IEnumerator current = stack.Peek();
                if (!current.MoveNext())
                {
                    stack.Pop();
                    (current as IDisposable)?.Dispose();
                    continue;
                }
                if (current.Current is IEnumerator child) { stack.Push(child); continue; }
                yield return current.Current;
            }
        }
        finally
        {
            while (stack.Count > 0) (stack.Pop() as IDisposable)?.Dispose();
        }
    }

    // Synchronous callers retain the same geometry and return-value contract.
    static void DrainLayoutWork(IEnumerator routine)
    {
        IEnumerator work = RunLayoutWork(routine);
        try { while (work.MoveNext()) { } }
        finally { (work as IDisposable)?.Dispose(); }
    }

    IEnumerator BuildBestLayoutWork(List<Vector2Int> sourceCells, string text, string tag, LayoutWork work, LayoutResult<LabelLayout> result)
    {
        if (sourceCells == null || sourceCells.Count == 0 || string.IsNullOrWhiteSpace(text))
            yield break;

        var countryContextResult = new LayoutResult<MaskContext>();
        yield return BuildCountryMaskWork(sourceCells, work, countryContextResult);
        if (work != null && work.Cancelled) yield break;
        MaskContext countryContext = countryContextResult.Value;
        if (countryContext == null || countryContext.mask.FilledCount == 0) yield break;
        countryContext.tag = tag;

        Vector2 probe = MeasureText(text, ProbeFontSize);
        if (probe.x <= EnvelopeEpsilon || probe.y <= EnvelopeEpsilon) yield break;

        var componentsResult = new LayoutResult<List<MaskComponent>>();
        yield return ExtractComponentsWork(countryContext.mask, work, componentsResult);
        if (work != null && work.Cancelled) yield break;
        List<MaskComponent> components = componentsResult.Value;
        if (components.Count == 0) yield break;
        components.Sort((a, b) => b.Area.CompareTo(a.Area));

        int largestArea = Mathf.Max(1, components[0].Area);
        int componentLimit = Mathf.Min(maximumComponentsToEvaluate, components.Count);
        LabelLayout best = null;

        for (int i = 0; i < componentLimit; i++)
        {
            MaskComponent component = components[i];
            if (i > 0 && component.Area < largestArea * minimumComponentAreaShare) break;

            var componentContextResult = new LayoutResult<MaskContext>();
            yield return CropComponentWork(component, countryContext, work, componentContextResult);
            if (work != null && work.Cancelled) yield break;
            MaskContext componentContext = componentContextResult.Value;
            var candidateResult = new LayoutResult<LabelLayout>();
            yield return FindBestTextLayoutWork(componentContext, text, work, candidateResult);
            if (work != null && work.Cancelled) yield break;
            LabelLayout candidate = candidateResult.Value;
            if (IsBetterLayout(candidate, best)) best = candidate;

            bool canOverflow = false;
            if (allowCoastalOverflow)
            {
                var overflowResult = new LayoutResult<bool>();
                yield return CanUseCoastalOverflowWork(componentContext, work, overflowResult);
                if (work != null && work.Cancelled) yield break;
                canOverflow = overflowResult.Value;
            }
            if (canOverflow)
            {
                var coastalResult = new LayoutResult<MaskContext>();
                yield return BuildCoastalMaskWork(componentContext, work, coastalResult);
                if (work != null && work.Cancelled) yield break;
                MaskContext coastal = coastalResult.Value;
                if (coastal.mask.FilledCount > componentContext.mask.FilledCount)
                {
                    var coastalLayoutResult = new LayoutResult<LabelLayout>();
                    yield return FindBestTextLayoutWork(coastal, text, work, coastalLayoutResult);
                    if (work != null && work.Cancelled) yield break;
                    candidate = coastalLayoutResult.Value;
                    // Deniz payı yalnız anlamlı bir okunabilirlik kazancı getiriyorsa kullanılır.
                    if (candidate != null) candidate.score *= .94f;
                    if (IsBetterLayout(candidate, best)) best = candidate;
                }
            }
        }

        result.Value = best;
        }

    IEnumerator FindBestTextLayoutWork(MaskContext context, string text, LayoutWork work, LayoutResult<LabelLayout> result)
    {
        LabelLayout best = null;
        foreach (string variant in BuildTextVariants(text, allowBalancedLines))
        {
            var candidateResult = new LayoutResult<LabelLayout>();
            yield return FindBestComponentLayoutWork(context, variant, MeasureText(variant, ProbeFontSize), work, candidateResult);
            if (work != null && work.Cancelled) yield break;
            LabelLayout candidate = candidateResult.Value;
            if (candidate == null) continue;
            candidate.text = variant;
            // Son aday gerçek TMP ölçüsü ve ID haritası çözünürlüğünde doğrulanır.
            Vector2 probe = MeasureText(variant, ProbeFontSize);
            float trackingResponse = MeasureTrackingWidthResponse(variant, probe);
            for (int attempt = 0; attempt < 24; attempt++)
            {
                float scale = candidate.fontSize / ProbeFontSize;
                Vector2 size = new Vector2(
                    (probe.x + trackingResponse * candidate.characterSpacing) * scale,
                    probe.y * scale);
                candidate.widthWorld = size.x;
                candidate.heightWorld = size.y;
                var fits = new LayoutResult<bool>();
                yield return FitsTextEnvelopeWork(candidate.context, candidate.center, candidate.angle, size.x, size.y, work, fits);
                if (work != null && work.Cancelled) yield break;
                if (fits.Value)
                {
                    yield return FitsSourceEnvelopeWork(candidate, work, fits);
                    if (work != null && work.Cancelled) yield break;
                    if (fits.Value) break;
                }
                candidate.fontSize *= .94f;
                candidate.score *= .94f;
                if (attempt == 23 || candidate.fontSize < minimumFontSize) { candidate = null; break; }
            }
            if (candidate == null) continue;
            if (variant.IndexOf('\n') >= 0) candidate.score *= .93f;
            if (IsBetterLayout(candidate, best)) best = candidate;
        }
        result.Value = best;
        }

    IEnumerator FindBestComponentLayoutWork(MaskContext context, string text, Vector2 probe, LayoutWork work, LayoutResult<LabelLayout> result)
    {
        var insetResult = new LayoutResult<InsetResult>();
        yield return BuildEuclideanInsetMaskWork(context.mask, maskPaddingCells, work, insetResult);
        if (work != null && work.Cancelled) yield break;
        BinaryMask insetMask = insetResult.Value.mask;
        float[] distanceSquared = insetResult.Value.distances;
        if (insetMask.FilledCount == 0) insetMask = context.mask;

        var regularResult = new LayoutResult<LabelLayout>();
        yield return FindBestRectangularLayoutWork(context, insetMask, probe, distanceSquared, text, work, regularResult);
        if (work != null && work.Cancelled) yield break;
        LabelLayout regular = regularResult.Value;
        LabelLayout elongated = null;
        if (text.IndexOf('\n') < 0)
        {
            var elongatedResult = new LayoutResult<LabelLayout>();
            yield return FindBestElongatedLayoutWork(context, text, probe, distanceSquared, work, elongatedResult);
            if (work != null && work.Cancelled) yield break;
            elongated = elongatedResult.Value;
        }
        // Uzun ince koridor, dolgun merkeze sığan daha büyük yazıyı ezemez.
        result.Value = IsBetterLayout(elongated, regular) ? elongated : regular;
        }

    IEnumerator FindBestRectangularLayoutWork(MaskContext context, BinaryMask insetMask, Vector2 probe,
        float[] distanceSquared, string text, LayoutWork work, LayoutResult<LabelLayout> result)
    {

        var anglesResult = new LayoutResult<List<float>>();
        yield return BuildCandidateAnglesWork(insetMask, work, anglesResult);
        if (work != null && work.Cancelled) yield break;
        List<float> angles = anglesResult.Value;
        var axis = new LayoutResult<AxisResult>();
        yield return FindPrincipalAxisWork(context.landMask ?? context.mask, work, axis);
        if (work != null && work.Cancelled) yield break;
        Vector2 massCenter = axis.Value.center;
        LabelLayout best = null;
        for (int i = 0; i < angles.Count; i++)
        {
            if (work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            float angle = angles[i];
            float rotation = -angle;
            BinaryMask rotated = insetMask;
            if (Mathf.Abs(rotation) >= .01f)
            {
                var rotatedResult = new LayoutResult<BinaryMask>();
                yield return RotateMaskWork(insetMask, rotation, work, rotatedResult);
                if (work != null && work.Cancelled) yield break;
                rotated = rotatedResult.Value;
            }
            var fitResult = new LayoutResult<RectangleFit>();
            yield return FindBestTextRectangleWork(rotated, context, angle, probe, massCenter, work, fitResult);
            if (work != null && work.Cancelled) yield break;
            RectangleFit fit = fitResult.Value;
            if (!fit.valid) continue;

            Vector2 rotatedCenter = new Vector2(
                fit.rectangle.x + (fit.rectangle.width - 1) * .5f,
                fit.rectangle.y + (fit.rectangle.height - 1) * .5f);
            Vector2 center = Mathf.Abs(rotation) < .01f
                ? rotatedCenter
                : RotatedPointToSource(rotatedCenter, insetMask, rotated, rotation);

            float fontSize = Mathf.Min(maximumFontSize, fit.fontSize * rectanglePaddingRatio);
            var fits = new LayoutResult<bool>();
            while (fontSize >= minimumFontSize)
            {
                yield return FitsTextEnvelopeWork(context, center, angle,
                    probe.x * fontSize / ProbeFontSize, probe.y * fontSize / ProbeFontSize, work, fits);
                if (work != null && work.Cancelled) yield break;
                if (fits.Value) break;
                fontSize *= .94f;
            }
            if (fontSize < minimumFontSize) continue;

            float worldAngle = GetReadableWorldAngle(angle);
            float angleRatio = Mathf.Abs(worldAngle) / Mathf.Max(1f, maximumTiltDegrees);
            float readability = 1f - horizontalPreference * angleRatio * angleRatio;
            GetWorldCellSize(context, angle, out float alongWorld, out _);
            float naturalWidth = probe.x * fontSize / ProbeFontSize;
            float targetWidth = Mathf.Min(fit.rectangle.width * alongWorld * rectanglePaddingRatio,
                naturalWidth * 1.18f);
            float trackingResponse = MeasureTrackingWidthResponse(text, probe);
            float spacing = Mathf.Min(balancedCharacterSpacing,
                CalculateCharacterSpacing(targetWidth, fontSize, probe.x, trackingResponse));
            Vector2 size = new Vector2((probe.x + trackingResponse * spacing) * fontSize / ProbeFontSize,
                probe.y * fontSize / ProbeFontSize);
            while (spacing > .1f)
            {
                yield return FitsTextEnvelopeWork(context, center, angle, size.x, size.y, work, fits);
                if (work != null && work.Cancelled) yield break;
                if (fits.Value) break;
                spacing *= .5f; size.x = (probe.x + trackingResponse * spacing) * fontSize / ProbeFontSize;
            }
            yield return FitsTextEnvelopeWork(context, center, angle, size.x, size.y, work, fits);
            if (work != null && work.Cancelled) yield break;
            if (!fits.Value)
            { spacing = 0f; size = probe * (fontSize / ProbeFontSize); }
            var layout = new LabelLayout
            {
                context = context,
                center = center,
                angle = angle,
                fontSize = fontSize,
                characterSpacing = spacing,
                widthWorld = size.x,
                heightWorld = size.y,
                score = fontSize * readability,
                clearanceSquared = SampleDistance(distanceSquared, context.mask, center),
                rectangleArea = fit.rectangle.Area
            };
            if (IsBetterLayout(layout, best)) best = layout;
        }

        result.Value = best;
        }

    IEnumerator FindBestTextRectangleWork(BinaryMask mask, MaskContext context, float angle, Vector2 probe,
        Vector2 massCenter, LayoutWork work, LayoutResult<RectangleFit> result)
    {
        var heights = new int[mask.Width];
        var stack = new int[mask.Width + 1];
        RectangleFit best = default;
        BinaryMask land = context.landMask ?? context.mask;
        float radians = angle * Mathf.Deg2Rad;
        Vector2 sourceAlong = new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
        Vector2 sourceAcross = new Vector2(-sourceAlong.y, sourceAlong.x);
        Vector2 rotatedOrigin = new Vector2((mask.Width - 1) * .5f, (mask.Height - 1) * .5f);
        Vector2 sourceOrigin = new Vector2((context.mask.Width - 1) * .5f, (context.mask.Height - 1) * .5f);

        GetWorldCellSize(context, angle, out float alongWorld, out float acrossWorld);
        if (alongWorld <= EnvelopeEpsilon || acrossWorld <= EnvelopeEpsilon) yield break;

        for (int y = 0; y < mask.Height; y++)
        {
            if (((y & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            for (int x = 0; x < mask.Width; x++)
                heights[x] = mask.Get(x, y) ? heights[x] + 1 : 0;

            int stackCount = 0;
            for (int x = 0; x <= mask.Width; x++)
            {
                int currentHeight = x == mask.Width ? 0 : heights[x];
                while (stackCount > 0 && heights[stack[stackCount - 1]] >= currentHeight)
                {
                    int top = stack[--stackCount];
                    int rectangleHeight = heights[top];
                    if (rectangleHeight <= 0) continue;
                    int left = stackCount == 0 ? 0 : stack[stackCount - 1] + 1;
                    int rectangleWidth = x - left;
                    float widthWorld = rectangleWidth * alongWorld;
                    float heightWorld = rectangleHeight * acrossWorld;
                    float fontSize = ProbeFontSize * Mathf.Min(widthWorld / probe.x, heightWorld / probe.y);
                    int area = rectangleWidth * rectangleHeight;
                    Vector2 rectangleCenter = new Vector2(left + (rectangleWidth - 1) * .5f,
                        y - (rectangleHeight - 1) * .5f);
                    Vector2 delta = rectangleCenter - rotatedOrigin;
                    Vector2 sourceCenter = sourceOrigin + sourceAlong * delta.x + sourceAcross * delta.y;
                    if (!land.Get(Mathf.RoundToInt(sourceCenter.x), Mathf.RoundToInt(sourceCenter.y))) continue;
                    float centerDistance = (sourceCenter - massCenter).sqrMagnitude /
                        Mathf.Max(1f, context.mask.Width * context.mask.Width + context.mask.Height * context.mask.Height);
                    float score = fontSize * (1f - .12f * centerDistance);

                    if (!best.valid || score > best.score + .001f ||
                        (Mathf.Abs(score - best.score) <= .001f && area > best.rectangle.Area))
                    {
                        best.valid = true;
                        best.fontSize = fontSize;
                        best.score = score;
                        best.rectangle = new IntRect
                        {
                            x = left,
                            y = y - rectangleHeight + 1,
                            width = rectangleWidth,
                            height = rectangleHeight
                        };
                    }
                }

                if (x < mask.Width) stack[stackCount++] = x;
            }
        }

        result.Value = best;
        }

    static IEnumerator RotateMaskWork(BinaryMask source, float rotationDegrees, LayoutWork work, LayoutResult<BinaryMask> output)
    {
        float radians = rotationDegrees * Mathf.Deg2Rad;
        float cosine = Mathf.Cos(radians);
        float sine = Mathf.Sin(radians);
        Vector2 sourceCenter = new Vector2((source.Width - 1) * .5f, (source.Height - 1) * .5f);
        int width = Mathf.Max(1,
            Mathf.CeilToInt(Mathf.Abs(source.Width * cosine) + Mathf.Abs(source.Height * sine)) + 2);
        int height = Mathf.Max(1,
            Mathf.CeilToInt(Mathf.Abs(source.Width * sine) + Mathf.Abs(source.Height * cosine)) + 2);
        var result = new BinaryMask(width, height);
        Vector2 targetCenter = new Vector2((width - 1) * .5f, (height - 1) * .5f);

        // Ters eşleme: target = R(rotation) * source olduğundan her target hücresi
        // source = R(-rotation) * target noktasından örneklenir.
        for (int y = 0; y < height; y++)
        {
            if (((y & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            for (int x = 0; x < width; x++)
            {
                float dx = x - targetCenter.x;
                float dy = y - targetCenter.y;
                int sourceX = Mathf.RoundToInt(dx * cosine + dy * sine + sourceCenter.x);
                int sourceY = Mathf.RoundToInt(-dx * sine + dy * cosine + sourceCenter.y);
                if (source.Get(sourceX, sourceY)) result.Set(x, y);
            }
        }

        output.Value = result;
        }

    IEnumerator BuildEuclideanInsetMaskWork(BinaryMask source, int clearance, LayoutWork work, LayoutResult<InsetResult> carrier)
    {
        int width = source.Width;
        int height = source.Height;
        float far = width * width + height * height + 1f;
        var intermediate = new float[width * height];
        var input = new float[Mathf.Max(width, height)];
        var output = new float[input.Length];
        var envelopeIndices = new int[input.Length];
        var envelopeBreaks = new float[input.Length + 1];

        // Felzenszwalb-Huttenlocher ayrılabilir karesel Öklid uzaklık dönüşümü:
        // önce sütunlar, sonra satırlar; toplam karmaşıklık O(genişlik * yükseklik).
        for (int x = 0; x < width; x++)
        {
            if (((x & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            for (int y = 0; y < height; y++) input[y] = source.Get(x, y) ? far : 0f;
            DistanceTransform1D(input, output, height, envelopeIndices, envelopeBreaks);
            for (int y = 0; y < height; y++) intermediate[x + y * width] = output[y];
        }

        float requiredSquared = clearance * clearance;
        var distanceSquared = new float[width * height];
        var result = new BinaryMask(width, height);
        for (int y = 0; y < height; y++)
        {
            if (((y & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            int row = y * width;
            for (int x = 0; x < width; x++) input[x] = intermediate[row + x];
            DistanceTransform1D(input, output, width, envelopeIndices, envelopeBreaks);
            for (int x = 0; x < width; x++)
            {
                if (((x & 7) == 0) && work != null && work.ShouldYield())
                {
                    yield return null;
                    work.RestartSlice();
                    if (work.Cancelled) yield break;
                }
                distanceSquared[row + x] = output[x];
                if (source.Get(x, y) && output[x] + EnvelopeEpsilon >= requiredSquared)
                    result.Set(x, y);
            }
        }

        carrier.Value = new InsetResult { mask = result, distances = distanceSquared };
        }

    IEnumerator BuildCountryMaskWork(List<Vector2Int> sourceCells, LayoutWork work, LayoutResult<MaskContext> result)
    {
        int worldWidth = Mathf.Max(1, cachedCoverageWidth);
        int unwrapStart = FindCircularUnwrapStart(sourceCells, worldWidth);
        int minX = int.MaxValue;
        int minY = int.MaxValue;
        int maxX = int.MinValue;
        int maxY = int.MinValue;

        for (int i = 0; i < sourceCells.Count; i++)
        {
            if (((i & 2047) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            Vector2Int cell = sourceCells[i];
            int x = cell.x < unwrapStart ? cell.x + worldWidth : cell.x;
            minX = Mathf.Min(minX, x);
            minY = Mathf.Min(minY, cell.y);
            maxX = Mathf.Max(maxX, x);
            maxY = Mathf.Max(maxY, cell.y);
        }

        int outerBorder = Mathf.Max(2, maskPaddingCells + 1);
        var mask = new BinaryMask(maxX - minX + 1 + outerBorder * 2,
            maxY - minY + 1 + outerBorder * 2);

        for (int i = 0; i < sourceCells.Count; i++)
        {
            if (((i & 2047) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            Vector2Int cell = sourceCells[i];
            int x = cell.x < unwrapStart ? cell.x + worldWidth : cell.x;
            mask.Set(x - minX + outerBorder, cell.y - minY + outerBorder);
        }

        result.Value = new MaskContext
        {
            mask = mask,
            offsetX = minX - outerBorder,
            offsetY = minY - outerBorder,
            sourceWidth = cachedCoverageWidth,
            sourceHeight = cachedCoverageHeight
        };
        }

    IEnumerator ExtractComponentsWork(BinaryMask source, LayoutWork work, LayoutResult<List<MaskComponent>> output)
    {
        var result = new List<MaskComponent>();
        int cellCount = source.Width * source.Height;
        EnsureComponentBuffers(cellCount);
        Array.Clear(componentVisitedBuffer, 0, cellCount);

        for (int y = 0; y < source.Height; y++)
        {
            if (((y & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            for (int x = 0; x < source.Width; x++)
            {
                int seed = x + y * source.Width;
                if (componentVisitedBuffer[seed] || !source.Get(x, y)) continue;

                var component = new MaskComponent();
                int stackCount = 0;
                componentStackBuffer[stackCount++] = seed;
                componentVisitedBuffer[seed] = true;

                int processedCells = 0;
                while (stackCount > 0)
                {
                    if (((processedCells++ & 2047) == 0) && work != null && work.ShouldYield())
                    {
                        yield return null;
                        work.RestartSlice();
                        if (work.Cancelled) yield break;
                    }
                    int index = componentStackBuffer[--stackCount];
                    int currentX = index % source.Width;
                    int currentY = index / source.Width;
                    component.Add(currentX, currentY);

                    for (int direction = 0; direction < ComponentDx.Length; direction++)
                    {
                        int nextX = currentX + ComponentDx[direction];
                        int nextY = currentY + ComponentDy[direction];
                        if (nextX < 0 || nextY < 0 || nextX >= source.Width || nextY >= source.Height)
                            continue;
                        int next = nextX + nextY * source.Width;
                        if (componentVisitedBuffer[next] || !source.Get(nextX, nextY)) continue;
                        componentVisitedBuffer[next] = true;
                        componentStackBuffer[stackCount++] = next;
                    }
                }

                result.Add(component);
            }
        }

        output.Value = result;
        }

    IEnumerator CropComponentWork(MaskComponent component, MaskContext source, LayoutWork work, LayoutResult<MaskContext> result)
    {
        int border = Mathf.Max(coastalOverflowCells + 2, maskPaddingCells + 1);
        int width = component.maxX - component.minX + 1 + border * 2;
        int height = component.maxY - component.minY + 1 + border * 2;
        var mask = new BinaryMask(width, height);

        for (int i = 0; i < component.cells.Count; i++)
        {
            if (((i & 2047) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            Vector2Int cell = component.cells[i];
            mask.Set(cell.x - component.minX + border, cell.y - component.minY + border);
        }

        result.Value = new MaskContext
        {
            mask = mask,
            tag = source.tag,
            offsetX = source.offsetX + component.minX - border,
            offsetY = source.offsetY + component.minY - border,
            sourceWidth = source.sourceWidth,
            sourceHeight = source.sourceHeight
        };
        }

    IEnumerator FitsTextEnvelopeWork(MaskContext context, Vector2 center, float angle,
        float widthWorld, float heightWorld, LayoutWork work, LayoutResult<bool> result)
    {
        // Callers reuse the result carrier; an early rejection must clear a prior success.
        result.Value = false;
        GetWorldCellSize(context, angle, out float alongWorld, out float acrossWorld);
        if (alongWorld <= EnvelopeEpsilon || acrossWorld <= EnvelopeEpsilon) yield break;

        float halfAlong = widthWorld / alongWorld * .5f;
        float halfAcross = heightWorld / acrossWorld * .5f;
        float radians = angle * Mathf.Deg2Rad;
        Vector2 along = new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
        Vector2 across = new Vector2(-along.y, along.x);
        BinaryMask land = context.landMask ?? context.mask;
        if (!land.Get(Mathf.RoundToInt(center.x), Mathf.RoundToInt(center.y))) yield break;
        int landSamples = 0;

        // Tam metin zarfının çevresini ve iç şeritlerini örnekle. Böylece döndürme
        // rasterizasyonundaki yarım hücrelik taşmalar ülke dışına çıkamaz.
        int alongSamples = Mathf.Max(Mathf.CeilToInt(halfAlong * 4f), 16);
        int acrossSamples = Mathf.Max(Mathf.CeilToInt(halfAcross * 4f), 6);
        for (int y = 0; y <= acrossSamples; y++)
        {
            if (((y & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            float acrossOffset = Mathf.Lerp(-halfAcross, halfAcross, y / (float)acrossSamples);
            for (int x = 0; x <= alongSamples; x++)
            {
                float alongOffset = Mathf.Lerp(-halfAlong, halfAlong, x / (float)alongSamples);
                Vector2 sample = center + along * alongOffset + across * acrossOffset;
                if (!context.mask.Get(Mathf.RoundToInt(sample.x), Mathf.RoundToInt(sample.y)))
                    yield break;
                if (land.Get(Mathf.RoundToInt(sample.x), Mathf.RoundToInt(sample.y))) landSamples++;
            }
        }

        result.Value = context.landMask == null || landSamples / (float)((alongSamples + 1) * (acrossSamples + 1)) >= minimumLandCoverage;
        }

    IEnumerator FitsSourceEnvelopeWork(LabelLayout layout, LayoutWork work, LayoutResult<bool> result)
    {
        result.Value = false;
        MaskContext context = layout.context;
        GetWorldCellSize(context, layout.angle, out float alongWorld, out float acrossWorld);
        Vector2 along = DirectionFromAngle(layout.angle);
        Vector2 across = new Vector2(-along.y, along.x);
        float halfWidth = layout.widthWorld / alongWorld * .5f;
        float halfHeight = layout.heightWorld / acrossWorld * .5f;
        float sourceScale = Mathf.Max(mapManager.idMap.width / (float)context.sourceWidth,
            mapManager.idMap.height / (float)context.sourceHeight);
        int nx = Mathf.Max(1, Mathf.CeilToInt(halfWidth * 4f * sourceScale));
        int ny = Mathf.Max(1, Mathf.CeilToInt(halfHeight * 4f * sourceScale));
        for (int y = 0; y <= ny; y++)
        {
            if (((y & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            for (int x = 0; x <= nx; x++)
            {
                Vector2 point = layout.center + along * Mathf.Lerp(-halfWidth, halfWidth, x / (float)nx) +
                    across * Mathf.Lerp(-halfHeight, halfHeight, y / (float)ny);
                float u = Mathf.Repeat((context.offsetX + point.x + .5f) / context.sourceWidth, 1f);
                float v = (context.offsetY + point.y + .5f) / context.sourceHeight;
                if (v < 0f || v > 1f) yield break;
                ProvinceData province = mapManager.GetProvinceAtUV(u, v);
                if (province == null) yield break;
                if (province.IsLand && province.DisplayedOwnerTag == context.tag) continue;
                if (context.landMask != null && province.IsSea) continue;
                yield break;
            }
        }
        result.Value = true;
        }

    static IEnumerator FindPrincipalAxisWork(BinaryMask mask, LayoutWork work, LayoutResult<AxisResult> result)
    {
        Vector2 center = Vector2.zero;
        float angle = 0f;
        float axisRatio = 1f;
        float fillRatio = 1f;
        if (mask == null || mask.FilledCount < 2)
        { result.Value = new AxisResult { center = center, angle = angle, axisRatio = axisRatio, fillRatio = fillRatio }; yield break; }

        int minX = mask.Width;
        int minY = mask.Height;
        int maxX = -1;
        int maxY = -1;
        double centerX = 0d;
        double centerY = 0d;
        for (int y = 0; y < mask.Height; y++)
        {
            if (((y & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            for (int x = 0; x < mask.Width; x++)
            {
                if (!mask.Get(x, y)) continue;
                centerX += x;
                centerY += y;
                minX = Mathf.Min(minX, x);
                minY = Mathf.Min(minY, y);
                maxX = Mathf.Max(maxX, x);
                maxY = Mathf.Max(maxY, y);
            }
        }
        centerX /= mask.FilledCount;
        centerY /= mask.FilledCount;
        center = new Vector2((float)centerX, (float)centerY);
        fillRatio = mask.FilledCount /
                    (float)Mathf.Max(1, (maxX - minX + 1) * (maxY - minY + 1));

        double xx = 0d;
        double yy = 0d;
        double xy = 0d;
        for (int y = 0; y < mask.Height; y++)
        {
            if (((y & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            for (int x = 0; x < mask.Width; x++)
            {
                if (!mask.Get(x, y)) continue;
                double dx = x - centerX;
                double dy = y - centerY;
                xx += dx * dx;
                yy += dy * dy;
                xy += dx * dy;
            }
        }

        double trace = xx + yy;
        double discriminant = Math.Sqrt(Math.Max(0d,
            (xx - yy) * (xx - yy) + 4d * xy * xy));
        double major = (trace + discriminant) * .5d / mask.FilledCount;
        double minor = (trace - discriminant) * .5d / mask.FilledCount;
        axisRatio = Mathf.Sqrt((float)(major / Math.Max(.25d, minor)));
        angle = NormalizeReadableAngle(
            (float)(.5d * Math.Atan2(2d * xy, xx - yy) * Mathf.Rad2Deg));
        result.Value = new AxisResult { valid = trace > EnvelopeEpsilon, center = center, angle = angle, axisRatio = axisRatio, fillRatio = fillRatio };
        }

    static IEnumerator FindPrincipalAngleWork(BinaryMask mask, LayoutWork work, LayoutResult<float> result)
    {
        if (mask == null || mask.FilledCount < 2) yield break;

        double centerX = 0d;
        double centerY = 0d;
        for (int y = 0; y < mask.Height; y++)
        {
            if (((y & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            for (int x = 0; x < mask.Width; x++)
                if (mask.Get(x, y))
                {
                    centerX += x;
                    centerY += y;
                }
        }
        centerX /= mask.FilledCount;
        centerY /= mask.FilledCount;

        double xx = 0d;
        double yy = 0d;
        double xy = 0d;
        for (int y = 0; y < mask.Height; y++)
        {
            if (((y & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            for (int x = 0; x < mask.Width; x++)
                if (mask.Get(x, y))
                {
                    double dx = x - centerX;
                    double dy = y - centerY;
                    xx += dx * dx;
                    yy += dy * dy;
                    xy += dx * dy;
                }

        }
        result.Value = NormalizeReadableAngle((float)(.5d * Math.Atan2(2d * xy, xx - yy) * Mathf.Rad2Deg));
        }

    IEnumerator BuildCandidateAnglesWork(BinaryMask mask, LayoutWork work, LayoutResult<List<float>> result)
    {
        var angles = new List<float>();
        AddCandidateAngle(angles, 0f);

        float maxTilt = Mathf.Clamp(maximumTiltDegrees, 0f, 80f);
        float step = Mathf.Clamp(angleStepDegrees, 4f, 20f);
        for (float angle = step; angle < maxTilt - .01f; angle += step)
        {
            AddCandidateAngle(angles, angle);
            AddCandidateAngle(angles, -angle);
        }
        if (maxTilt > .01f)
        {
            AddCandidateAngle(angles, maxTilt);
            AddCandidateAngle(angles, -maxTilt);
        }

        var principalAngleResult = new LayoutResult<float>();
        yield return FindPrincipalAngleWork(mask, work, principalAngleResult);
        if (work != null && work.Cancelled) yield break;
        float principalAngle = principalAngleResult.Value;
        AddCandidateAngle(angles, principalAngle);
        AddCandidateAngle(angles, principalAngle - step * .5f);
        AddCandidateAngle(angles, principalAngle + step * .5f);
        result.Value = angles;
        }

    static IEnumerator FindProjectionRangeWork(BinaryMask mask, Vector2 center, Vector2 direction, LayoutWork work, LayoutResult<ProjectionResult> result)
    {
        float minimum = float.PositiveInfinity;
        float maximum = float.NegativeInfinity;
        for (int y = 0; y < mask.Height; y++)
        {
            if (((y & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            for (int x = 0; x < mask.Width; x++)
            {
                if (!mask.Get(x, y)) continue;
                float projection = Vector2.Dot(new Vector2(x, y) - center, direction);
                minimum = Mathf.Min(minimum, projection);
                maximum = Mathf.Max(maximum, projection);
            }
        }
        result.Value = new ProjectionResult { valid = maximum - minimum > EnvelopeEpsilon, minimum = minimum, maximum = maximum };
        }

    static IEnumerator FindElongatedSeedsWork(BinaryMask mask, float[] distanceSquared,
        Vector2 center, Vector2 direction, float minimumProjection, float maximumProjection, LayoutWork work, LayoutResult<List<Vector2>> output)
    {
        var bestCells = new Vector2Int[ElongatedSeedCount];
        var bestScores = new float[ElongatedSeedCount];
        var hasCell = new bool[ElongatedSeedCount];
        for (int i = 0; i < bestScores.Length; i++) bestScores[i] = float.NegativeInfinity;

        float span = maximumProjection - minimumProjection;
        Vector2 across = new Vector2(-direction.y, direction.x);
        for (int y = 0; y < mask.Height; y++)
        {
            if (((y & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            for (int x = 0; x < mask.Width; x++)
            {
                if (!mask.Get(x, y)) continue;
                Vector2 delta = new Vector2(x, y) - center;
                float projection = Vector2.Dot(delta, direction);
                float normalized = Mathf.InverseLerp(minimumProjection, maximumProjection,
                    projection);
                int bucket = Mathf.Clamp(Mathf.RoundToInt(
                    (normalized - .12f) / .76f * (ElongatedSeedCount - 1)),
                    0, ElongatedSeedCount - 1);
                float target = Mathf.Lerp(minimumProjection, maximumProjection,
                    Mathf.Lerp(.12f, .88f, bucket / (float)(ElongatedSeedCount - 1)));
                float projectionError = projection - target;
                float acrossError = Vector2.Dot(delta, across);
                int index = x + y * mask.Width;
                float clearance = distanceSquared != null ? distanceSquared[index] : 1f;
                float score = clearance - projectionError * projectionError * .35f -
                              acrossError * acrossError * .015f;
                if (score <= bestScores[bucket]) continue;
                bestScores[bucket] = score;
                bestCells[bucket] = new Vector2Int(x, y);
                hasCell[bucket] = true;
            }
        }

        var result = new List<Vector2>(ElongatedSeedCount);
        for (int i = 0; i < ElongatedSeedCount; i++)
        {
            if (!hasCell[i]) continue;
            Vector2 seed = bestCells[i];
            if (result.Count == 0 || (result[result.Count - 1] - seed).sqrMagnitude > .25f)
                result.Add(seed);
        }
        output.Value = result;
        }

    IEnumerator FindBestElongatedLayoutWork(MaskContext context, string text, Vector2 probe,
        float[] distanceSquared, LayoutWork work, LayoutResult<LabelLayout> result)
    {
        BinaryMask mask = context.mask;
        if (mask == null || mask.FilledCount < 8) yield break;

        var axis = new LayoutResult<AxisResult>();
        yield return FindPrincipalAxisWork(mask, work, axis);
        if (work != null && work.Cancelled) yield break;
        if (!axis.Value.valid) yield break;
        Vector2 shapeCenter = axis.Value.center;
        float principalAngle = axis.Value.angle;
        float axisRatio = axis.Value.axisRatio;
        float fillRatio = axis.Value.fillRatio;
        if (axisRatio < elongatedAxisRatioThreshold || fillRatio > elongatedMaximumFillRatio)
            yield break;

        Vector2 principalDirection = DirectionFromAngle(principalAngle);
        var projection = new LayoutResult<ProjectionResult>();
        yield return FindProjectionRangeWork(mask, shapeCenter, principalDirection, work, projection);
        if (work != null && work.Cancelled) yield break;
        if (!projection.Value.valid) yield break;
        float minimumProjection = projection.Value.minimum;
        float maximumProjection = projection.Value.maximum;

        float projectedSpan = maximumProjection - minimumProjection;
        // İzdüşüm uzunluğunun karesi / alan, eski iskelet L²/A kapısının doğrusal
        // maliyetli vekilidir. Küçük tolerans raster uçlarının yuvarlanmasını telafi eder.
        float backboneRatio = projectedSpan * projectedSpan * ProjectedSpanRasterTolerance /
                              Mathf.Max(1f, mask.FilledCount);
        if (backboneRatio < elongatedBackboneRatioThreshold) yield break;

        var seedsResult = new LayoutResult<List<Vector2>>();
        yield return FindElongatedSeedsWork(mask, distanceSquared, shapeCenter, principalDirection, minimumProjection, maximumProjection, work, seedsResult);
        if (work != null && work.Cancelled) yield break;
        List<Vector2> seeds = seedsResult.Value;
        if (seeds.Count < 2) yield break;

        GetWorldCellSize(context, principalAngle, out float principalAlongWorld, out _);
        float backboneWorldLength = projectedSpan * principalAlongWorld;
        if (backboneWorldLength <= EnvelopeEpsilon) yield break;

        float trackingResponse = MeasureTrackingWidthResponse(text, probe);
        var finalists = new List<LabelLayout>(ElongatedFinalistBudget);
        for (int i = 0; i < seeds.Count; i++)
        {
            Vector2 before = seeds[Mathf.Max(0, i - 1)];
            Vector2 after = seeds[Mathf.Min(seeds.Count - 1, i + 1)];
            Vector2 tangent = after - before;
            float localAngle = tangent.sqrMagnitude > EnvelopeEpsilon
                ? Mathf.Atan2(tangent.y, tangent.x) * Mathf.Rad2Deg
                : principalAngle;

            for (int angleIndex = 0; angleIndex < ElongatedAngleOffsets.Length; angleIndex++)
            {
                float angle = Mathf.Clamp(NormalizeReadableAngle(
                        localAngle + ElongatedAngleOffsets[angleIndex]),
                    -elongatedMaximumTiltDegrees, elongatedMaximumTiltDegrees);
                LabelLayout candidate = BuildElongatedCandidate(context, seeds[i], angle,
                    probe, trackingResponse, distanceSquared, backboneWorldLength);
                InsertElongatedFinalist(finalists, candidate);
            }
        }

        LabelLayout best = null;
        for (int i = 0; i < finalists.Count; i++)
        {
            LabelLayout candidate = finalists[i];
            // Liste doğrulanmamış üst sınıra göre sıralıdır. Bu üst sınır mevcut
            // doğrulanmış sonucu geçemiyorsa sonraki adaylar da geçemez.
            if (best != null && !IsBetterElongatedLayout(candidate, best)) break;
            var finalized = new LayoutResult<bool>();
            yield return TryFinalizeElongatedCandidateWork(candidate, probe, trackingResponse, work, finalized);
            if (work != null && work.Cancelled) yield break;
            if (finalized.Value && IsBetterElongatedLayout(candidate, best))
                best = candidate;
        }
        result.Value = best;
        }

    IEnumerator TryFinalizeElongatedCandidateWork(LabelLayout candidate, Vector2 probe,
        float trackingResponse, LayoutWork work, LayoutResult<bool> result)
    {
        float targetWidthWorld = candidate.widthWorld;
        float fontSize = candidate.fontSize;
        float maximumTrackedProbeWidth = probe.x +
                                         trackingResponse * TrackingLimit;

        // EDT hızlı üst sınırdır. Yalnız en iyi birkaç adayın tam zarfını denetle;
        // böylece doğruluk kapısı korunurken aday başına yoğun ızgara taraması kalkar.
        for (int attempt = 0; attempt < 7 && fontSize >= minimumFontSize; attempt++)
        {
            float widthWorld = Mathf.Min(targetWidthWorld,
                maximumTrackedProbeWidth * fontSize / ProbeFontSize);
            float heightWorld = probe.y * fontSize / ProbeFontSize;
            var fits = new LayoutResult<bool>();
            yield return FitsTextEnvelopeWork(candidate.context, candidate.center, candidate.angle,
                widthWorld, heightWorld, work, fits);
            if (work != null && work.Cancelled) yield break;
            if (fits.Value)
            {
                candidate.fontSize = fontSize;
                candidate.widthWorld = widthWorld;
                candidate.heightWorld = heightWorld;
                candidate.characterSpacing = Mathf.Min(TrackingLimit,
                    CalculateCharacterSpacing(widthWorld, fontSize, probe.x, trackingResponse));
                UpdateElongatedScore(candidate);
                result.Value = true; yield break;
            }

            targetWidthWorld *= .94f;
            fontSize *= .94f;
        }
        yield break;
        }

    IEnumerator CanUseCoastalOverflowWork(MaskContext context, LayoutWork work, LayoutResult<bool> result)
    {
        var axis = new LayoutResult<AxisResult>();
        yield return FindPrincipalAxisWork(context.mask, work, axis);
        if (work != null && work.Cancelled) yield break;
        float axisRatio = axis.Value.axisRatio, fillRatio = axis.Value.fillRatio;
        if (axisRatio >= elongatedAxisRatioThreshold || fillRatio <= elongatedMaximumFillRatio) { result.Value = true; yield break; }
        // Kara sınırı olmayan bileşenler adadır. Ülke adı listesi veya bölge sabiti gerekmez.
        bool touchesSea = false;
        for (int y = 0; y < context.mask.Height; y++)
        {
            if (((y & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            for (int x = 0; x < context.mask.Width; x++)
            {
                if (!context.mask.Get(x, y)) continue;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        ProvinceData province = CoverageProvince(context, x + dx, y + dy);
                        if (province == null) continue;
                        if (province.IsLand && province.DisplayedOwnerTag != context.tag) yield break;
                        touchesSea |= province.IsSea;
                    }
            }
        }
        result.Value = touchesSea;
        }

    IEnumerator BuildCoastalMaskWork(MaskContext source, LayoutWork work, LayoutResult<MaskContext> result)
    {
        var mask = new BinaryMask(source.mask.Width, source.mask.Height);
        var steps = new int[mask.Width * mask.Height];
        var queue = new Queue<Vector2Int>();
        for (int y = 0; y < mask.Height; y++)
        {
            if (((y & 7) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            for (int x = 0; x < mask.Width; x++)
                if (source.mask.Get(x, y)) { mask.Set(x, y); queue.Enqueue(new Vector2Int(x, y)); }
        }
        // Küçük adaya kıta kadar deniz tahsis etme; yayılma yalnız bilinen denizde yürür.
        int radius = Mathf.Min(coastalOverflowCells,
            Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt(source.mask.FilledCount) * .18f)));
        int processedCells = 0;
        while (queue.Count > 0)
        {
            if (((processedCells++ & 2047) == 0) && work != null && work.ShouldYield())
            {
                yield return null;
                work.RestartSlice();
                if (work.Cancelled) yield break;
            }
            Vector2Int cell = queue.Dequeue();
            int nextStep = steps[cell.x + cell.y * mask.Width] + 1;
            if (nextStep > radius) continue;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int x = cell.x + dx, y = cell.y + dy;
                    if (x <= 0 || y <= 0 || x >= mask.Width - 1 || y >= mask.Height - 1 || mask.Get(x, y)) continue;
                    ProvinceData province = CoverageProvince(source, x, y);
                    if (province == null || !province.IsSea) continue;
                    mask.Set(x, y);
                    steps[x + y * mask.Width] = nextStep;
                    queue.Enqueue(new Vector2Int(x, y));
                }
        }
        result.Value = new MaskContext { mask = mask, landMask = source.mask, tag = source.tag,
            offsetX = source.offsetX, offsetY = source.offsetY,
            sourceWidth = source.sourceWidth, sourceHeight = source.sourceHeight };
        }
}
