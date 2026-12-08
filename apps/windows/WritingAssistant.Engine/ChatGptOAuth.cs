using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Web;

namespace WritingAssistant.Engine;

internal sealed class ChatGptOAuth(HttpClient http, TimeProvider clock)
{
    internal const string Issuer = "https://auth.openai.com";
    internal const string Resource = "https://api.openai.com/v1";
    internal const string PlanScope = "chatgpt.tokens.use.direct";
    private const string CallbackPath = "/auth/callback";
    private const string TokenEndpoint = Issuer + "/api/accounts/oauth/token";

    internal async Task<ChatGptProfile> SignIn(string hostId, ChatGptProfile? previous, Action<Uri> openBrowser,
        CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        var cancel = deadline.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(4);
        var callback = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}{CallbackPath}");
        string state = RandomValue(), nonce = RandomValue(), verifier = RandomValue();
        var query = new Dictionary<string, string>
        {
            ["client_id"] = previous?.ClientId ?? "dynamic_agent_client", ["ext_agent_host_id"] = hostId,
            ["response_type"] = "code", ["redirect_uri"] = callback.AbsoluteUri, ["resource"] = Resource,
            ["scope"] = "openid profile email offline_access resource.invoke " + PlanScope,
            ["state"] = state, ["nonce"] = nonce, ["code_challenge_method"] = "S256",
            ["code_challenge"] = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
        };
        if (previous is null) query["agent_name_hint"] = "TypeOn";
        if (previous?.Email is { Length: > 0 } email) query["login_hint"] = email;
        openBrowser(new Uri(Issuer + "/api/accounts/authorize?" + string.Join('&', query.Select(pair =>
            Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)))));

        var authorization = await Receive(listener, callback, state, previous?.ClientId, cancel).ConfigureAwait(false);
        var credentials = await Exchange(new()
        {
            ["grant_type"] = "authorization_code", ["client_id"] = authorization.ClientId,
            ["code"] = authorization.Code, ["code_verifier"] = verifier,
            ["redirect_uri"] = callback.AbsoluteUri, ["resource"] = Resource,
        }, cancel).ConfigureAwait(false);
        using var jwks = await http.GetFromJsonAsync<JsonDocument>(Issuer + "/.well-known/jwks.json", cancel).ConfigureAwait(false);
        var identity = ValidateIdentity(credentials.IdentityToken, jwks?.RootElement ?? default, authorization.ClientId, nonce, clock.GetUtcNow());
        if (previous is not null && previous.Subject != identity.Subject)
            throw new ChatGptException("chatgpt_invalid_identity");
        return new(authorization.ClientId, identity.Subject, identity.Email, credentials.AccessToken, credentials.RefreshToken,
            credentials.IdentityToken, credentials.Scope ?? "", Expiry(credentials));
    }

    internal async Task<ChatGptProfile> Refresh(ChatGptProfile profile, CancellationToken token)
    {
        if (string.IsNullOrEmpty(profile.RefreshToken)) throw new ChatGptException("chatgpt_sign_in");
        var credentials = await Exchange(new()
        {
            ["grant_type"] = "refresh_token", ["client_id"] = profile.ClientId,
            ["refresh_token"] = profile.RefreshToken, ["resource"] = Resource,
        }, token).ConfigureAwait(false);
        return profile with
        {
            AccessToken = credentials.AccessToken, RefreshToken = credentials.RefreshToken ?? profile.RefreshToken,
            Scope = credentials.Scope ?? profile.Scope, ExpiresAt = Expiry(credentials),
        };
    }

    internal async Task<bool> Revoke(ChatGptProfile profile, CancellationToken token)
    {
        if (string.IsNullOrEmpty(profile.RefreshToken)) return true;
        using var metadata = await http.GetFromJsonAsync<JsonDocument>(Issuer + "/.well-known/openid-configuration", token)
            .ConfigureAwait(false);
        string? endpoint = Text(metadata?.RootElement ?? default, "revocation_endpoint");
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.GetLeftPart(UriPartial.Authority) != Issuer ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Query.Length != 0)
            return false;
        using var body = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["token"] = profile.RefreshToken, ["token_type_hint"] = "refresh_token", ["client_id"] = profile.ClientId,
        });
        using var result = await http.PostAsync(uri, body, token).ConfigureAwait(false);
        return result.StatusCode == HttpStatusCode.OK;
    }

    private DateTimeOffset Expiry(Tokens credentials) => clock.GetUtcNow().AddSeconds(credentials.Lifetime);

    private async Task<Tokens> Exchange(Dictionary<string, string> fields, CancellationToken token)
    {
        using var body = new FormUrlEncodedContent(fields);
        using var result = await http.PostAsync(TokenEndpoint, body, token).ConfigureAwait(false);
        if (!result.IsSuccessStatusCode)
        {
            using var error = await result.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: token).ConfigureAwait(false);
            throw new ChatGptException(Text(error?.RootElement ?? default, "error") is "invalid_grant" or "invalid_client"
                ? "chatgpt_sign_in" : "chatgpt_unavailable");
        }
        var credentials = await result.Content.ReadFromJsonAsync<Tokens>(cancellationToken: token).ConfigureAwait(false);
        if (credentials is null || !string.Equals(credentials.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            credentials.Lifetime is <= 0 or > 86400 || string.IsNullOrWhiteSpace(credentials.AccessToken) ||
            credentials.AccessToken.Any(char.IsWhiteSpace))
            throw new ChatGptException("chatgpt_unavailable");
        return credentials;
    }

    internal static (string Subject, string? Email) ValidateIdentity(string? jwt, JsonElement jwks, string clientId,
        string nonce, DateTimeOffset now)
    {
        try
        {
            if (jwt is null || jwt.Length > 32768 || jwt.Split('.') is not [var header, var body, var signature])
                throw new ChatGptException("chatgpt_invalid_identity");
            using var metadata = JsonDocument.Parse(Base64Url.DecodeFromChars(header));
            string? kid = Text(metadata.RootElement, "kid");
            if (Text(metadata.RootElement, "alg") != "RS256" || string.IsNullOrEmpty(kid) ||
                !jwks.TryGetProperty("keys", out var keys) || keys.ValueKind != JsonValueKind.Array)
                throw new ChatGptException("chatgpt_invalid_identity");
            var matching = keys.EnumerateArray().Where(key => Text(key, "kid") == kid && Text(key, "kty") == "RSA" &&
                Text(key, "use") is null or "sig" && Text(key, "alg") is null or "RS256").ToArray();
            if (matching is not [var key] || Text(key, "n") is not { } modulus || Text(key, "e") is not { } exponent)
                throw new ChatGptException("chatgpt_invalid_identity");
            using var rsa = RSA.Create();
            rsa.ImportParameters(new() { Modulus = Base64Url.DecodeFromChars(modulus), Exponent = Base64Url.DecodeFromChars(exponent) });
            if (!rsa.VerifyData(Encoding.ASCII.GetBytes(header + "." + body), Base64Url.DecodeFromChars(signature),
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new ChatGptException("chatgpt_invalid_identity");
            using var payload = JsonDocument.Parse(Base64Url.DecodeFromChars(body));
            var claims = payload.RootElement;
            if (Text(claims, "iss") != Issuer || Text(claims, "nonce") != nonce || !Audience(claims, clientId) ||
                !claims.TryGetProperty("exp", out var expiry) || !expiry.TryGetInt64(out long seconds) ||
                seconds <= now.ToUnixTimeSeconds() || Text(claims, "sub") is not { Length: > 0 and <= 512 } subject)
                throw new ChatGptException("chatgpt_invalid_identity");
            return (subject, Text(claims, "email"));
        }
        catch (Exception error) when (error is FormatException or JsonException or CryptographicException or InvalidOperationException)
        {
            throw new ChatGptException("chatgpt_invalid_identity");
        }
    }

    private static bool Audience(JsonElement claims, string expected) => claims.TryGetProperty("aud", out var audience) &&
        (audience.ValueKind == JsonValueKind.String && audience.ValueEquals(expected) ||
         audience.ValueKind == JsonValueKind.Array && audience.EnumerateArray().Any(value =>
             value.ValueKind == JsonValueKind.String && value.ValueEquals(expected)) &&
         (audience.GetArrayLength() == 1 || Text(claims, "azp") == expected));

    internal static string? Text(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object &&
        value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static string RandomValue() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static async Task<(string Code, string ClientId)> Receive(TcpListener listener, Uri callback, string state,
        string? registered, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            using var browser = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
            attempt.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                using var stream = browser.GetStream();
                var input = new byte[16384];
                int used = 0;
                for (int read; used < input.Length &&
                    (read = await stream.ReadAsync(input.AsMemory(used), attempt.Token).ConfigureAwait(false)) != 0;)
                {
                    used += read;
                    if (input.AsSpan(0, used).IndexOf("\r\n\r\n"u8) >= 0) break;
                }
                string line = Encoding.ASCII.GetString(input, 0, used).Split("\r\n", 2)[0];
                var parameters = line.Split(' ') is ["GET", var target, "HTTP/1.1" or "HTTP/1.0"] &&
                    target.StartsWith(CallbackPath + "?", StringComparison.Ordinal) &&
                    Uri.TryCreate(callback, target, out var uri) ? HttpUtility.ParseQueryString(uri.Query) : null;
                bool matched = parameters?.GetValues("state") is [var returned] && state == returned;
                await Reply(stream, matched, attempt.Token).ConfigureAwait(false);
                if (!matched) continue;
                if (parameters!.GetValues("error") is not null) throw new ChatGptException("chatgpt_denied");
                string? issued = parameters.GetValues("client_id") is [var id] ? id : null;
                string? clientId = registered ?? issued;
                if (clientId is null || !clientId.StartsWith("oaiapp_", StringComparison.Ordinal) || clientId.Length > 256 ||
                    issued is not null && clientId != issued || parameters.GetValues("code") is not [var code] || code.Length is < 1 or > 8192)
                    throw new ChatGptException("chatgpt_sign_in");
                return (code, clientId);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            catch (IOException) when (!token.IsCancellationRequested) { }
        }
        throw new OperationCanceledException(token);
    }

    private static async Task Reply(NetworkStream stream, bool matched, CancellationToken token)
    {
        string text = matched ? "Return to TypeOn to finish connecting your ChatGPT account." : "This request does not match the TypeOn sign-in.";
        string status = matched ? "200 OK" : "400 Bad Request";
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/plain\r\n" +
            $"Cache-Control: no-store\r\nConnection: close\r\nContent-Length: {text.Length}\r\n\r\n{text}"), token).ConfigureAwait(false);
    }

    private sealed record Tokens([property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("token_type")] string TokenType, [property: JsonPropertyName("expires_in")] int Lifetime,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken, [property: JsonPropertyName("id_token")] string? IdentityToken,
        [property: JsonPropertyName("scope")] string? Scope);
}

internal sealed record ChatGptProfile(string ClientId, string Subject, string? Email, string? AccessToken, string? RefreshToken,
    string? IdentityToken, string Scope, DateTimeOffset ExpiresAt)
{
    internal bool CanUsePlan => !string.IsNullOrEmpty(AccessToken) && Scope.Split(' ').Contains(ChatGptOAuth.PlanScope);

    internal ChatGptProfile SignedOut() => this with { AccessToken = null, RefreshToken = null, IdentityToken = null, Scope = "", ExpiresAt = default };
}

public sealed class ChatGptException(string code) : Exception(code);
