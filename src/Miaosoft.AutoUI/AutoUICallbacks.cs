namespace Miaosoft.AutoUI;

internal static class AutoUICallbacks
{
    internal static void Invoke<T>(Action<T>? subscribers, T value)
    {
        if (subscribers is null) return;
        foreach (var subscriber in subscribers.GetInvocationList().Cast<Action<T>>())
        {
            try { subscriber(value); }
            catch { }
        }
    }
}
