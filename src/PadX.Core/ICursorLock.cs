namespace PadX.Core;

/// <summary>Starts a temporary cursor lock for one eligible slide.</summary>
public interface ICursorLock
{
    /// <param name="expiresAt">The input heartbeat deadline in <see cref="Environment.TickCount64"/> milliseconds.</param>
    ICursorLockLease Acquire(long expiresAt);
}

/// <summary>A slide's lock request. Releasing it must immediately allow cursor movement.</summary>
public interface ICursorLockLease
{
    void Renew(long expiresAt);
    void Release(string reason);
}
