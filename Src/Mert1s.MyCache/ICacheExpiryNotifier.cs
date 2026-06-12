namespace Mert1s.MyCache;

public interface ICacheExpiryNotifier
{
    void NotifyEarlierExpiry(DateTime expiresAt);
}
