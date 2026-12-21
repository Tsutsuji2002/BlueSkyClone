using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;

namespace BSkyClone.Services;

/// <summary>
/// Wraps the primary IDistributedCache (Redis) with an in-memory IMemoryCache fallback
/// so transient Redis outages or read-only replica errors never cause 500s on login
/// or wipe out feeds/timeline responses.
/// </summary>
public sealed class ResilientDistributedCache : IDistributedCache
{
    private readonly IDistributedCache _primary;
    private readonly IMemoryCache _fallback;
    private readonly ILogger<ResilientDistributedCache> _logger;
    private long _lastWarningTicks;

    public ResilientDistributedCache(
        IDistributedCache primary,
        IMemoryCache fallback,
        ILogger<ResilientDistributedCache> logger)
    {
        _primary = primary;
        _fallback = fallback;
        _logger = logger;
    }

    private static string FallbackKey(string key) => $"__redis_fb:{key}";

    private void LogThrottledWarning(Exception ex, string operation, string key)
    {
        var nowTicks = DateTime.UtcNow.Ticks;
        var lastTicks = Interlocked.Read(ref _lastWarningTicks);
        if (nowTicks - lastTicks >= TimeSpan.FromSeconds(30).Ticks &&
            Interlocked.CompareExchange(ref _lastWarningTicks, nowTicks, lastTicks) == lastTicks)
        {
            _logger.LogWarning(ex, "[ResilientCache] Primary cache failed during {Operation} for {Key}; using in-memory fallback.", operation, key);
        }
    }

    private static MemoryCacheEntryOptions ToMemoryOptions(DistributedCacheEntryOptions? options)
    {
        var memOptions = new MemoryCacheEntryOptions();
        if (options != null)
        {
            memOptions.AbsoluteExpiration = options.AbsoluteExpiration;
            memOptions.AbsoluteExpirationRelativeToNow = options.AbsoluteExpirationRelativeToNow;
            memOptions.SlidingExpiration = options.SlidingExpiration;
        }

        if (memOptions.AbsoluteExpiration == null &&
            memOptions.AbsoluteExpirationRelativeToNow == null &&
            memOptions.SlidingExpiration == null)
        {
            memOptions.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
        }

        return memOptions;
    }

    public byte[]? Get(string key)
    {
        try
        {
            var value = _primary.Get(key);
            if (value != null)
            {
                return value;
            }
        }
        catch (Exception ex)
        {
            LogThrottledWarning(ex, nameof(Get), key);
        }

        return _fallback.TryGetValue(FallbackKey(key), out byte[]? fallbackValue) ? fallbackValue : null;
    }

    public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
    {
        try
        {
            var value = await _primary.GetAsync(key, token);
            if (value != null)
            {
                return value;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Callers pass short cache timeouts (e.g., 5s); treat cache timeout as miss/fallback.
        }
        catch (Exception ex)
        {
            LogThrottledWarning(ex, nameof(GetAsync), key);
        }

        return _fallback.TryGetValue(FallbackKey(key), out byte[]? fallbackValue) ? fallbackValue : null;
    }

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
    {
        try
        {
            _primary.Set(key, value, options);
            _fallback.Remove(FallbackKey(key));
        }
        catch (Exception ex)
        {
            LogThrottledWarning(ex, nameof(Set), key);
            _fallback.Set(FallbackKey(key), value, ToMemoryOptions(options));
        }
    }

    public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
    {
        try
        {
            await _primary.SetAsync(key, value, options, token);
            _fallback.Remove(FallbackKey(key));
        }
        catch (Exception ex)
        {
            LogThrottledWarning(ex, nameof(SetAsync), key);
            _fallback.Set(FallbackKey(key), value, ToMemoryOptions(options));
        }
    }

    public void Refresh(string key)
    {
        try
        {
            _primary.Refresh(key);
        }
        catch (Exception ex)
        {
            LogThrottledWarning(ex, nameof(Refresh), key);
        }

        _fallback.TryGetValue(FallbackKey(key), out _);
    }

    public async Task RefreshAsync(string key, CancellationToken token = default)
    {
        try
        {
            await _primary.RefreshAsync(key, token);
        }
        catch (Exception ex)
        {
            LogThrottledWarning(ex, nameof(RefreshAsync), key);
        }

        _fallback.TryGetValue(FallbackKey(key), out _);
    }

    public void Remove(string key)
    {
        _fallback.Remove(FallbackKey(key));
        try
        {
            _primary.Remove(key);
        }
        catch (Exception ex)
        {
            LogThrottledWarning(ex, nameof(Remove), key);
        }
    }

    public async Task RemoveAsync(string key, CancellationToken token = default)
    {
        _fallback.Remove(FallbackKey(key));
        try
        {
            await _primary.RemoveAsync(key, token);
        }
        catch (Exception ex)
        {
            LogThrottledWarning(ex, nameof(RemoveAsync), key);
        }
    }
}
