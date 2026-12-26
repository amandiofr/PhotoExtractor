using OpenCvSharp;
using System.Windows.Forms;

partial class MainForm
{
    Point2f[] ComputeCorners()
    {
        var lines = selectedBorders.Select(b => b!.Value).ToArray();
        bool[] isHoriz = lines.Select(l =>
            Math.Abs(l.P2.X - l.P1.X) >= Math.Abs(l.P2.Y - l.P1.Y)).ToArray();
        var horizLines = lines.Where((_, i) =>  isHoriz[i]).ToArray();
        var vertLines  = lines.Where((_, i) => !isHoriz[i]).ToArray();
        if (horizLines.Length == 2 && vertLines.Length == 2)
            return new[]
            {
                LineIntersect(horizLines[0], vertLines[0]),
                LineIntersect(horizLines[0], vertLines[1]),
                LineIntersect(horizLines[1], vertLines[1]),
                LineIntersect(horizLines[1], vertLines[0]),
            };
        return new[]
        {
            LineIntersect(lines[0], lines[1]),
            LineIntersect(lines[1], lines[2]),
            LineIntersect(lines[2], lines[3]),
            LineIntersect(lines[3], lines[0]),
        };
    }

    (Point2f, Point2f)[] ComputeBorderSegments()
    {
        var lines = selectedBorders.Select(b => b!.Value).ToArray();
        bool[] isHoriz = lines.Select(l =>
            Math.Abs(l.P2.X - l.P1.X) >= Math.Abs(l.P2.Y - l.P1.Y)).ToArray();
        var result = new (Point2f, Point2f)[4];

        var hIdx = Enumerable.Range(0, 4).Where(i =>  isHoriz[i]).ToArray();
        var vIdx = Enumerable.Range(0, 4).Where(i => !isHoriz[i]).ToArray();

        if (hIdx.Length == 2 && vIdx.Length == 2)
        {
            var c = new[]
            {
                LineIntersect(lines[hIdx[0]], lines[vIdx[0]]),
                LineIntersect(lines[hIdx[0]], lines[vIdx[1]]),
                LineIntersect(lines[hIdx[1]], lines[vIdx[1]]),
                LineIntersect(lines[hIdx[1]], lines[vIdx[0]]),
            };
            result[hIdx[0]] = (c[0], c[1]);
            result[hIdx[1]] = (c[3], c[2]);
            result[vIdx[0]] = (c[0], c[3]);
            result[vIdx[1]] = (c[1], c[2]);
        }
        else
        {
            var c = new[]
            {
                LineIntersect(lines[0], lines[1]),
                LineIntersect(lines[1], lines[2]),
                LineIntersect(lines[2], lines[3]),
                LineIntersect(lines[3], lines[0]),
            };
            result[0] = (c[3], c[0]);
            result[1] = (c[0], c[1]);
            result[2] = (c[1], c[2]);
            result[3] = (c[2], c[3]);
        }

        return result;
    }

    void OnExtractManual(object? sender, EventArgs e)
    {
        if (image == null || selectedBorders.Any(b => b == null)) return;
        var corners = ComputeCorners();
        string outPath = NextOutputPath(loadedImagePath!);
        string outName = Path.GetFileName(outPath);
        try
        {
            using Mat photo = ExtractPhoto(image, corners);
            WriteJpeg(photo, outPath);
        }
        catch (Exception ex)
        {
            // Bords conservés et zone non marquée DONE : on peut réessayer
            labelStatus.Text = $"Not saved: {outName}";
            MessageBox.Show(this,
                $"\"{outName}\" was not saved.\n\n{WriteErrorReason(ex, outPath)}\n\nFolder: {Path.GetDirectoryName(outPath)}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        doneCenters.Add(new Point2f(corners.Average(c => c.X), corners.Average(c => c.Y)));
        for (int i = 0; i < 4; i++) selectedBorders[i] = null;
        extractOrientation = 0;
        orientationTouched = false;
        btnExtractManual.Enabled = false;
        btnRefine.Enabled = false;
        btnParallel.Enabled = false;
        SetActiveMode(0);
        labelStatus.Text = $"Saved: {outName}"; // après SetActiveMode, qui réécrit la barre de statut
        UpdateDisplay();
    }

    Mat ExtractPhoto(Mat src, Point2f[] corners)
    {
        Mat warped = WarpQuad(src, corners);
        if (extractOrientation == 0) return warped;

        var rotFlag = extractOrientation switch
        {
            1 => RotateFlags.Rotate90Counterclockwise,
            2 => RotateFlags.Rotate180,
            _ => RotateFlags.Rotate90Clockwise
        };
        Mat rotated = new Mat();
        Cv2.Rotate(warped, rotated, rotFlag);
        warped.Dispose();
        return rotated;
    }

    // Pas de Cv2.ImWrite : il renvoie false sans dire pourquoi et refuse les noms hors page de codes Windows
    static void WriteJpeg(Mat img, string path)
    {
        if (!Cv2.ImEncode(".jpg", img, out byte[] data, new[] { (int)ImwriteFlags.JpegQuality, 95 }))
            throw new IOException("The JPEG image could not be created.");

        bool created = false;
        try
        {
            using var file = new FileStream(path, FileMode.CreateNew);
            created = true;
            file.Write(data);
        }
        catch
        {
            // Disque plein par exemple : ne pas laisser une image tronquée
            if (created) try { File.Delete(path); } catch { }
            throw;
        }
    }

    static string WriteErrorReason(Exception ex, string path) => ex switch
    {
        _ when !Directory.Exists(Path.GetDirectoryName(path)) => "The folder no longer exists or cannot be reached.",
        UnauthorizedAccessException => "Writing is not allowed here (read-only or no permission).",
        IOException { HResult: unchecked((int)0x80070070) or unchecked((int)0x80070027) } => "The disk is full.",
        _ => ex.Message
    };

    static Mat WarpQuad(Mat src, Point2f[] quad)
    {
        var sorted = quad.OrderBy(p => p.X + p.Y).ToArray();
        Point2f tl = sorted[0];
        Point2f br = sorted[3];
        Point2f tr = quad.OrderBy(p => p.Y - p.X).First();
        Point2f bl = quad.OrderBy(p => p.X - p.Y).First();

        float w = Math.Max(Dist(tl, tr), Dist(bl, br));
        float h = Math.Max(Dist(tl, bl), Dist(tr, br));

        var dst = new Point2f[]
        {
            new(0, 0), new(w - 1, 0),
            new(w - 1, h - 1), new(0, h - 1)
        };

        Mat M = Cv2.GetPerspectiveTransform(new[] { tl, tr, br, bl }, dst);
        Mat warped = new Mat();
        Cv2.WarpPerspective(src, warped, M, new OpenCvSharp.Size((int)w, (int)h));
        return warped;
    }

    static string NextOutputPath(string sourcePath)
    {
        string dir  = Path.GetDirectoryName(sourcePath)!;
        string stem = Path.GetFileNameWithoutExtension(sourcePath);
        for (int n = 1; n <= 99; n++)
        {
            string candidate = Path.Combine(dir, $"{stem}_{n:D2}_Extractored.jpg");
            if (!File.Exists(candidate)) return candidate;
        }
        return Path.Combine(dir, $"{stem}_{Guid.NewGuid():N}.jpg");
    }
}
