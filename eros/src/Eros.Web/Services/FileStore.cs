using Eros.Web.Infrastructure;

namespace Eros.Web.Services;

public sealed record FileUpload(string FileName, string ContentType, byte[] Content);

/// <summary>Stores uploads outside the web root under random names (NFR-06).</summary>
public sealed class FileStore
{
    public const long MaxBytes = 5 * 1024 * 1024;
    public const int MaxFilesPerRequest = 3;

    private static readonly Dictionary<string, string[]> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = ["application/pdf"],
        [".jpg"] = ["image/jpeg", "image/jpg", "image/pjpeg"],
        [".jpeg"] = ["image/jpeg", "image/jpg", "image/pjpeg"],
        [".png"] = ["image/png"],
    };

    public FileStore(string root)
    {
        Root = root;
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    /// <summary>BR-G07: extension, declared content type and file signature must agree; max 5 MB.</summary>
    public static void Validate(FileUpload f, bool pdfOnly = false)
    {
        var ext = Path.GetExtension(f.FileName);
        var typeOk = Allowed.TryGetValue(ext, out var types)
                     && types.Contains(f.ContentType, StringComparer.OrdinalIgnoreCase)
                     && SignatureMatches(ext, f.Content)
                     && (!pdfOnly || ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase));
        if (!typeOk)
            throw new AppException("UNSUPPORTED_FILE_TYPE", 415, pdfOnly ? "val.pdfOnly" : "MSG-11");
        if (f.Content.LongLength > MaxBytes)
            throw new AppException("FILE_TOO_LARGE", 413, "MSG-12");
        if (f.Content.LongLength == 0)
            throw new AppException("UNSUPPORTED_FILE_TYPE", 415, "MSG-11");
    }

    private static bool SignatureMatches(string ext, byte[] c) => ext.ToLowerInvariant() switch
    {
        ".pdf" => c.Length > 4 && c[0] == 0x25 && c[1] == 0x50 && c[2] == 0x44 && c[3] == 0x46,
        ".png" => c.Length > 8 && c[0] == 0x89 && c[1] == 0x50 && c[2] == 0x4E && c[3] == 0x47,
        ".jpg" or ".jpeg" => c.Length > 3 && c[0] == 0xFF && c[1] == 0xD8 && c[2] == 0xFF,
        _ => false
    };

    public static string NormalizeContentType(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".png" => "image/png",
        _ => "image/jpeg"
    };

    public string Save(byte[] content)
    {
        var name = Guid.NewGuid().ToString("N");
        File.WriteAllBytes(Path.Combine(Root, name), content);
        return name;
    }

    public Stream Open(string storagePath) => File.OpenRead(Path.Combine(Root, Path.GetFileName(storagePath)));

    public void Delete(string storagePath)
    {
        try { File.Delete(Path.Combine(Root, Path.GetFileName(storagePath))); } catch (IOException) { }
    }

    public void Clear()
    {
        foreach (var f in Directory.GetFiles(Root)) File.Delete(f);
    }
}
