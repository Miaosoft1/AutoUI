namespace Miaosoft.AutoUI;

public sealed class AutoUIAttachRequest
{
    public string Name { get; }
    public IReadOnlyList<AutoUISelector> Candidates { get; }

    public AutoUIAttachRequest(string name, params AutoUISelector[] candidates)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(candidates);
        if (candidates.Length == 0) throw new ArgumentException("At least one attach candidate is required.", nameof(candidates));
        Name = name;
        Candidates = candidates.Select(selector =>
        {
            ArgumentNullException.ThrowIfNull(selector);
            selector.Validate();
            return selector;
        }).ToArray();
    }
}

public sealed record AutoUIAttachmentIdentity(ProviderKind Provider, string Scope);

internal sealed class AutoUIAttachmentCache(ProviderKind provider, AutoUISelector selected, string scope)
{
    internal ProviderKind Provider { get; } = provider;
    internal AutoUISelector Selected { get; } = selected;
    internal AutoUIAttachmentIdentity Identity { get; set; } = new(provider, scope);
}

public sealed class AutoUIAttachedTarget : AutoUIControl
{
    internal AutoUIAttachedTarget(
        AutoUIRuntime runtime,
        AutoUIControl? parent,
        AutoUISelector selected,
        ProviderKind provider,
        string scope,
        string name) : base(runtime, selected, parent, name)
    {
        Attachment = new(provider, selected, scope);
    }

    public ProviderKind AccessProvider => Attachment!.Provider;
    public AutoUISelector AccessSelector => Attachment!.Selected;
    public AutoUIAttachmentIdentity Identity => Attachment!.Identity;
}
