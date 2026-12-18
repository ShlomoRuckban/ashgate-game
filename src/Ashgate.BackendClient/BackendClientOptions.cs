namespace Ashgate.BackendClient;

/// <summary>Where the backend is and how long a call may take. The caller reads both from its own configuration.</summary>
public sealed record BackendClientOptions
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The backend's absolute http or https address; may carry a path (<c>https://host/api/</c>).</summary>
    public Uri? BaseUrl { get; init; }

    /// <summary>How long one call may take before it counts as <see cref="BackendFailure.Unreachable"/>. Null or not positive: <see cref="DefaultTimeout"/>. Over <see cref="MaxTimeout"/>: the client's constructor throws.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>The longest timeout <see cref="HttpClient"/> takes.</summary>
    public static readonly TimeSpan MaxTimeout = TimeSpan.FromMilliseconds(int.MaxValue);

    internal TimeSpan EffectiveTimeout => Timeout switch
    {
        { } t when t > MaxTimeout => throw new ArgumentException($"BackendClientOptions.Timeout must be at most {MaxTimeout}, got {t}."),
        { } t when t > TimeSpan.Zero => t,
        _ => DefaultTimeout,
    };

    /// <summary>The base address with a trailing slash, so relative paths keep its path.</summary>
    internal Uri NormalizedBaseUrl()
    {
        if (BaseUrl is null)
        {
            throw new ArgumentException("BackendClientOptions.BaseUrl is required: the backend's absolute http or https address.");
        }
        // The address is never quoted back: a key put in this field by mistake would land in a log.
        if (!BaseUrl.IsAbsoluteUri)
        {
            throw new ArgumentException("BackendClientOptions.BaseUrl must be an absolute http or https address, not a relative one.");
        }
        if (BaseUrl.UserInfo.Length > 0 || BaseUrl.Query.Length > 0 || BaseUrl.Fragment.Length > 0)
        {
            throw new ArgumentException("BackendClientOptions.BaseUrl must not carry user info, a query or a fragment.");
        }
        if (BaseUrl.Scheme != Uri.UriSchemeHttp && BaseUrl.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("BackendClientOptions.BaseUrl must be an http or https address.");
        }
        var text = BaseUrl.GetLeftPart(UriPartial.Path);
        return new Uri(text.EndsWith('/') ? text : text + "/");
    }
}
