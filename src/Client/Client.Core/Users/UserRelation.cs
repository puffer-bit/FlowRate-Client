namespace Client.Core.Users;

/// <summary>
/// What the current user keeps about another one on the server. A blocked contact stays a contact and is shown as one
/// again once unblocked.
/// </summary>
public sealed record UserRelation(UserModel User, bool IsContact, bool IsBlocked)
{
    /// <summary>Neither a contact nor blocked: the server keeps nothing.</summary>
    public bool IsEmpty => !IsContact && !IsBlocked;
}
