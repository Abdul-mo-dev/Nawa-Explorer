namespace Nawa.Documents;

/// <summary>An overlapping recognition tile and the unique original-image region that owns its words.</summary>
public sealed record OcrTile(int X, int Y, int Width, int Height, double OwnerLeft, double OwnerTop, double OwnerRight, double OwnerBottom)
{
    public bool Owns(OcrWord word)
    {
        var centerX = word.X + word.Width / 2; var centerY = word.Y + word.Height / 2;
        return centerX >= OwnerLeft && centerY >= OwnerTop && centerX < OwnerRight && centerY < OwnerBottom;
    }
}

/// <summary>A PDF text baseline in unrotated page coordinates, with counterclockwise rotation in degrees.</summary>
public sealed record OcrPdfWord(string Text, double X, double Y, double Width, double Height, double Rotation);

/// <summary>Geometry shared by the actual OS provider, image review, searchable PDF layers, and tests.</summary>
public static class OcrGeometry
{
    public static OcrPoint ImageToPdfPoint(OcrPoint point, double imageWidth, double imageHeight, PdfOcrBounds crop, int pageRotation)
    {
        if (!double.IsFinite(point.X + point.Y + imageWidth + imageHeight) || imageWidth <= 0 || imageHeight <= 0) throw new ArgumentException("Invalid display geometry.");
        var u = point.X / imageWidth; var v = point.Y / imageHeight;
        return (((pageRotation % 360) + 360) % 360) switch
        {
            0 => new(crop.X + u * crop.Width, crop.Y + (1 - v) * crop.Height),
            90 => new(crop.X + v * crop.Width, crop.Y + u * crop.Height),
            180 => new(crop.X + (1 - u) * crop.Width, crop.Y + v * crop.Height),
            270 => new(crop.X + (1 - v) * crop.Width, crop.Y + (1 - u) * crop.Height),
            _ => throw new ArgumentException("PDF page rotation must be a multiple of 90 degrees.")
        };
    }
    public static OcrPoint PdfToImagePoint(OcrPoint point, double imageWidth, double imageHeight, PdfOcrBounds crop, int pageRotation)
    {
        if (!double.IsFinite(point.X + point.Y + imageWidth + imageHeight + crop.X + crop.Y + crop.Width + crop.Height) || imageWidth <= 0 || imageHeight <= 0 || crop.Width <= 0 || crop.Height <= 0) throw new ArgumentException("Invalid PDF geometry.");
        var x = (point.X - crop.X) / crop.Width; var y = (point.Y - crop.Y) / crop.Height;
        return (((pageRotation % 360) + 360) % 360) switch
        {
            0 => new(x * imageWidth, (1 - y) * imageHeight),
            90 => new(y * imageWidth, x * imageHeight),
            180 => new((1 - x) * imageWidth, y * imageHeight),
            270 => new((1 - y) * imageWidth, (1 - x) * imageHeight),
            _ => throw new ArgumentException("PDF page rotation must be a multiple of 90 degrees.")
        };
    }

    public static IReadOnlyList<OcrTile> PlanTiles(int width, int height, uint engineMaximum)
    {
        OcrProtocol.ValidateDimensions(width, height);
        if (engineMaximum is < 128 or > 100000) throw new InvalidDataException("Windows returned an invalid OCR image dimension limit.");
        var maximum = (int)Math.Min(engineMaximum, OcrProtocol.MaximumSide);
        var overlap = Math.Min(96, maximum / 8);
        static List<(int Start, int Size, double Left, double Right)> Axis(int length, int limit, int overlap)
        {
            var starts = new List<int> { 0 };
            while (starts[^1] + limit < length) starts.Add(Math.Min(starts[^1] + limit - overlap, length - limit));
            var result = new List<(int, int, double, double)>();
            for (var i = 0; i < starts.Count; i++)
            {
                var size = Math.Min(limit, length - starts[i]);
                var left = i == 0 ? 0 : (starts[i] + starts[i - 1] + Math.Min(limit, length - starts[i - 1])) / 2d;
                var right = i + 1 == starts.Count ? length + .01 : (starts[i] + size + starts[i + 1]) / 2d;
                result.Add((starts[i], size, left, right));
            }
            return result;
        }
        var horizontal = Axis(width, maximum, overlap); var vertical = Axis(height, maximum, overlap);
        if ((long)horizontal.Count * vertical.Count > 256) throw new InvalidDataException("This image would require more than 256 Windows OCR tiles. Reduce its dimensions.");
        return (from y in vertical from x in horizontal select new OcrTile(x.Start, y.Start, x.Size, y.Size, x.Left, y.Left, x.Right, y.Right)).ToArray();
    }

    /// <summary>Windows gives rotated-image bounds. Apply its clockwise TextAngle about the tile centre.</summary>
    public static OcrWord? FromWindowsBounds(string text, double x, double y, double width, double height, double? clockwiseAngle, OcrTile tile, int imageWidth, int imageHeight, int line)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!double.IsFinite(x + y + width + height) || width <= 0 || height <= 0 || line < 0) throw new InvalidDataException("Windows returned invalid OCR word bounds.");
        var angle = clockwiseAngle ?? 0; if (!double.IsFinite(angle)) throw new InvalidDataException("Windows returned an invalid OCR text angle.");
        var radians = angle * Math.PI / 180; var cosine = Math.Cos(radians); var sine = Math.Sin(radians);
        OcrPoint Transform(double px, double py)
        {
            var dx = px - tile.Width / 2d; var dy = py - tile.Height / 2d;
            return new(tile.X + tile.Width / 2d + dx * cosine - dy * sine, tile.Y + tile.Height / 2d + dx * sine + dy * cosine);
        }
        OcrPoint[] corners = [Transform(x, y), Transform(x + width, y), Transform(x + width, y + height), Transform(x, y + height)];
        // Words cut off by the physical image edge have no reliable rectangular text geometry.
        if (corners.Any(point => point.X < -.5 || point.Y < -.5 || point.X > imageWidth + .5 || point.Y > imageHeight + .5)) return null;
        corners = corners.Select(point => new OcrPoint(Math.Clamp(point.X, 0, imageWidth), Math.Clamp(point.Y, 0, imageHeight))).ToArray();
        var left = corners.Min(point => point.X); var top = corners.Min(point => point.Y);
        var right = corners.Max(point => point.X); var bottom = corners.Max(point => point.Y);
        if (right <= left || bottom <= top) return null;
        return new(text, left, top, right - left, bottom - top, null, corners, line);
    }

    public static OcrPdfWord ToPdf(OcrWord word, int imageWidth, int imageHeight, double cropX, double cropY, double cropWidth, double cropHeight, int pageRotation)
    {
        OcrProtocol.ValidateDimensions(imageWidth, imageHeight);
        if (!double.IsFinite(cropX + cropY + cropWidth + cropHeight) || cropWidth <= 0 || cropHeight <= 0) throw new ArgumentException("Invalid PDF crop rectangle.");
        var rotation = ((pageRotation % 360) + 360) % 360;
        if (rotation is not (0 or 90 or 180 or 270)) throw new ArgumentException("PDF page rotation must be a multiple of 90 degrees.");
        var corners = word.Corners ?? [new(word.X, word.Y), new(word.X + word.Width, word.Y), new(word.X + word.Width, word.Y + word.Height), new(word.X, word.Y + word.Height)];
        if (corners.Count != 4) throw new ArgumentException("An OCR word must have four image corners.");
        OcrPoint Map(OcrPoint point)
        {
            if (!double.IsFinite(point.X + point.Y) || point.X < 0 || point.Y < 0 || point.X > imageWidth || point.Y > imageHeight) throw new ArgumentException("OCR word corners lie outside the source image.");
            var u = point.X / imageWidth; var v = point.Y / imageHeight;
            return rotation switch
            {
                0 => new(cropX + u * cropWidth, cropY + (1 - v) * cropHeight),
                90 => new(cropX + v * cropWidth, cropY + u * cropHeight),
                180 => new(cropX + (1 - u) * cropWidth, cropY + v * cropHeight),
                _ => new(cropX + (1 - v) * cropWidth, cropY + (1 - u) * cropHeight)
            };
        }
        var bottomLeft = Map(corners[3]); var bottomRight = Map(corners[2]); var topLeft = Map(corners[0]);
        var dx = bottomRight.X - bottomLeft.X; var dy = bottomRight.Y - bottomLeft.Y;
        var width = Math.Sqrt(dx * dx + dy * dy); var hx = topLeft.X - bottomLeft.X; var hy = topLeft.Y - bottomLeft.Y;
        var height = Math.Sqrt(hx * hx + hy * hy);
        if (width <= 0 || height <= 0) throw new ArgumentException("OCR word geometry is empty.");
        return new(word.Text, bottomLeft.X, bottomLeft.Y, width, height, Math.Atan2(dy, dx) * 180 / Math.PI);
    }
}
