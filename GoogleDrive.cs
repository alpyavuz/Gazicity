using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace KoopTakip;

public record GoogleDriveConfig(string ClientId, string ClientSecret, string RefreshToken, string FolderId, string ConnectedEmail);
public record DriveFile(string Id, string Name, long SizeBytes, string CreatedAt);

/// <summary>Google Drive'a OAuth2 (yetkilendirme kodu akışı) ile bağlanma ve yedek dosyası yükleme/listeleme/indirme.</summary>
public static class GoogleDrive
{
    private static readonly HttpClient Http = new();
    private const string Scope = "https://www.googleapis.com/auth/drive.file https://www.googleapis.com/auth/userinfo.email";

    public static GoogleDriveConfig ReadConfig(SqliteConnection con)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT client_id,client_secret,refresh_token,folder_id,connected_email FROM google_drive_settings WHERE id=1";
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return new GoogleDriveConfig("", "", "", "", "");
        return new GoogleDriveConfig(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4));
    }

    public static bool IsConnected(GoogleDriveConfig cfg) => !string.IsNullOrWhiteSpace(cfg.RefreshToken);

    public static string BuildAuthUrl(string clientId, string redirectUri, string state)
    {
        var q = $"client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
                $"&response_type=code&scope={Uri.EscapeDataString(Scope)}&access_type=offline&prompt=consent&state={Uri.EscapeDataString(state)}";
        return "https://accounts.google.com/o/oauth2/v2/auth?" + q;
    }

    /// <summary>Yetkilendirme kodunu refresh token ile değiştirir; bağlanan Google hesabının e-postasını da alır.</summary>
    public static async Task<(string? RefreshToken, string? Email, string? Error)> ExchangeCodeAsync(
        string clientId, string clientSecret, string code, string redirectUri)
    {
        var form = new Dictionary<string, string>
        {
            ["client_id"] = clientId, ["client_secret"] = clientSecret, ["code"] = code,
            ["grant_type"] = "authorization_code", ["redirect_uri"] = redirectUri
        };
        using var resp = await Http.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(form));
        string body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) return (null, null, $"Google token hatası ({(int)resp.StatusCode}): {body}");

        using var doc = JsonDocument.Parse(body);
        string? refreshToken = doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
        string? accessToken = doc.RootElement.TryGetProperty("access_token", out var at) ? at.GetString() : null;
        if (string.IsNullOrEmpty(refreshToken))
            return (null, null, "Google, refresh token döndürmedi. Google hesap ayarlarınızdan (myaccount.google.com/permissions) bu uygulamanın erişimini kaldırıp tekrar bağlanmayı deneyin.");

        string? email = null;
        if (!string.IsNullOrEmpty(accessToken))
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/oauth2/v2/userinfo");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var uresp = await Http.SendAsync(req);
            if (uresp.IsSuccessStatusCode)
            {
                using var udoc = JsonDocument.Parse(await uresp.Content.ReadAsStringAsync());
                email = udoc.RootElement.TryGetProperty("email", out var e) ? e.GetString() : null;
            }
        }
        return (refreshToken, email, null);
    }

    private static async Task<(string? AccessToken, string? Error)> GetAccessTokenAsync(GoogleDriveConfig cfg)
    {
        if (!IsConnected(cfg)) return (null, "Google Drive bağlı değil (Parametreler → Google Drive Ayarları).");
        var form = new Dictionary<string, string>
        {
            ["client_id"] = cfg.ClientId, ["client_secret"] = cfg.ClientSecret,
            ["refresh_token"] = cfg.RefreshToken, ["grant_type"] = "refresh_token"
        };
        using var resp = await Http.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(form));
        string body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) return (null, $"Google token yenileme hatası: {body}");
        using var doc = JsonDocument.Parse(body);
        return (doc.RootElement.TryGetProperty("access_token", out var at) ? at.GetString() : null, null);
    }

    /// <summary>"Koop Yedekleri" klasörü yoksa oluşturur, id'sini döner (varsa mevcut id kullanılır).</summary>
    public static async Task<(string? FolderId, string? Error)> EnsureFolderAsync(GoogleDriveConfig cfg)
    {
        if (!string.IsNullOrWhiteSpace(cfg.FolderId)) return (cfg.FolderId, null);
        var (token, err) = await GetAccessTokenAsync(cfg);
        if (token == null) return (null, err);

        var payload = JsonSerializer.Serialize(new { name = "Koop Yedekleri", mimeType = "application/vnd.google-apps.folder" });
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.googleapis.com/drive/v3/files");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var resp = await Http.SendAsync(req);
        string body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) return (null, $"Klasör oluşturulamadı: {body}");
        using var doc = JsonDocument.Parse(body);
        return (doc.RootElement.GetProperty("id").GetString(), null);
    }

    public static async Task<string?> UploadFileAsync(GoogleDriveConfig cfg, string filePath)
    {
        var (token, err) = await GetAccessTokenAsync(cfg);
        if (token == null) return err;

        var metadata = new Dictionary<string, object> { ["name"] = Path.GetFileName(filePath) };
        if (!string.IsNullOrWhiteSpace(cfg.FolderId)) metadata["parents"] = new[] { cfg.FolderId };

        using var content = new MultipartContent("related");
        content.Add(new StringContent(JsonSerializer.Serialize(metadata), Encoding.UTF8, "application/json"));
        var fileBytes = await File.ReadAllBytesAsync(filePath);
        var filePart = new ByteArrayContent(fileBytes);
        filePart.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(filePart);

        using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Content = content;
        using var resp = await Http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return $"Drive yükleme hatası ({(int)resp.StatusCode}): {await resp.Content.ReadAsStringAsync()}";
        return null;
    }

    public static async Task<(List<DriveFile>? Files, string? Error)> ListFilesAsync(GoogleDriveConfig cfg)
    {
        var (token, err) = await GetAccessTokenAsync(cfg);
        if (token == null) return (null, err);

        string q = string.IsNullOrWhiteSpace(cfg.FolderId)
            ? "trashed=false and mimeType='application/octet-stream'"
            : $"'{cfg.FolderId}' in parents and trashed=false";
        string url = $"https://www.googleapis.com/drive/v3/files?q={Uri.EscapeDataString(q)}&fields=files(id,name,size,createdTime)&orderBy=createdTime desc&pageSize=100";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await Http.SendAsync(req);
        string body = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode) return (null, $"Drive listeleme hatası: {body}");

        using var doc = JsonDocument.Parse(body);
        var list = new List<DriveFile>();
        if (doc.RootElement.TryGetProperty("files", out var arr))
            foreach (var f in arr.EnumerateArray())
                list.Add(new DriveFile(
                    f.GetProperty("id").GetString() ?? "",
                    f.GetProperty("name").GetString() ?? "",
                    f.TryGetProperty("size", out var sz) && long.TryParse(sz.GetString(), out var szl) ? szl : 0,
                    f.TryGetProperty("createdTime", out var ct) ? ct.GetString() ?? "" : ""));
        return (list, null);
    }

    public static async Task<(byte[]? Bytes, string? Error)> DownloadFileAsync(GoogleDriveConfig cfg, string fileId)
    {
        var (token, err) = await GetAccessTokenAsync(cfg);
        if (token == null) return (null, err);

        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://www.googleapis.com/drive/v3/files/{fileId}?alt=media");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await Http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) return (null, $"Drive indirme hatası: {await resp.Content.ReadAsStringAsync()}");
        return (await resp.Content.ReadAsByteArrayAsync(), null);
    }
}
