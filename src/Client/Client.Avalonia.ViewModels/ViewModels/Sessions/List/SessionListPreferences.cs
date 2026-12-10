using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Client.Application.Ports.Repositories;
using Microsoft.Extensions.Logging;

namespace Client.ViewModels.Sessions.List;

/// <summary>
/// What the user chose for the list of a coordinator and is kept between runs: the muted chats and
/// the collapsed categories and their colors. A failed read gives nothing, a failed write is only logged.
/// </summary>
public sealed partial class SessionListPreferences(IMutedChatsRepository mutedChats,
    ICollapsedSectionsRepository collapsedSections, ILogger<SessionListPreferences> logger)
{
    // Kept in the same set of keys as the collapsed sections, one key per colored category
    private const string CategoryColorKeyPrefix = "sessionCategoryColor:";
    private const string CollapsedCategoryKeyPrefix = "sessionCategory:";
    private readonly ILogger _logger = logger;

    /// <summary>The chats muted now, with the time each mute ends at, null for one the user ends.</summary>
    public async Task<IReadOnlyDictionary<int, DateTimeOffset?>> LoadMutedChatsAsync(string coordinatorInstanceId)
    {
        try
        {
            return await mutedChats.GetUntilAsync(coordinatorInstanceId);
        }
        catch (Exception exception)
        {
            LogMutedChatsLoadFailed(exception);
            return new Dictionary<int, DateTimeOffset?>();
        }
    }

    public async Task SaveChatMuteAsync(string coordinatorInstanceId, int chatId, bool isMuted, DateTimeOffset? until = null)
    {
        try
        {
            await mutedChats.SetAsync(coordinatorInstanceId, chatId, isMuted, until);
        }
        catch (Exception exception)
        {
            LogChatMuteSaveFailed(exception, chatId);
        }
    }

    public async Task<IReadOnlyCollection<int>> LoadCollapsedCategoriesAsync(string coordinatorInstanceId)
    {
        var prefix = CollapsedCategoryKey(coordinatorInstanceId, 0)[..^1];
        try
        {
            return (await collapsedSections.GetAsync())
                .Where(key => key.StartsWith(prefix, StringComparison.Ordinal))
                .Select(key => int.TryParse(key.AsSpan(prefix.Length), out var id) ? id : 0)
                .Where(id => id > 0)
                .ToHashSet();
        }
        catch (Exception exception)
        {
            LogCollapsedCategoriesLoadFailed(exception);
            return [];
        }
    }

    public async Task SaveCategoryCollapseAsync(string coordinatorInstanceId, int categoryId, bool isCollapsed)
    {
        try
        {
            await collapsedSections.SetAsync(CollapsedCategoryKey(coordinatorInstanceId, categoryId), isCollapsed);
        }
        catch (Exception exception)
        {
            LogCategoryCollapseSaveFailed(exception, categoryId);
        }
    }

    public async Task<IReadOnlyDictionary<int, CategoryColor>> LoadCategoryColorsAsync(string coordinatorInstanceId)
    {
        var prefix = $"{CategoryColorKeyPrefix}{coordinatorInstanceId}:";
        var colors = new Dictionary<int, CategoryColor>();
        try
        {
            foreach (var key in await collapsedSections.GetAsync())
            {
                if (!key.StartsWith(prefix, StringComparison.Ordinal))
                    continue;

                var parts = key[prefix.Length..].Split(':');
                if (parts.Length == 2 && int.TryParse(parts[0], out var id) && CategoryColor.Find(parts[1]) is { } color)
                    colors[id] = color;
            }
        }
        catch (Exception exception)
        {
            LogCategoryColorsLoadFailed(exception);
        }

        return colors;
    }

    public async Task SaveCategoryColorAsync(string coordinatorInstanceId, int categoryId, CategoryColor? color)
    {
        var prefix = $"{CategoryColorKeyPrefix}{coordinatorInstanceId}:{categoryId}:";
        try
        {
            foreach (var key in await collapsedSections.GetAsync())
            {
                if (key.StartsWith(prefix, StringComparison.Ordinal))
                    await collapsedSections.SetAsync(key, false);
            }

            if (color != null)
                await collapsedSections.SetAsync(prefix + color.Key, true);
        }
        catch (Exception exception)
        {
            LogCategoryColorSaveFailed(exception, categoryId);
        }
    }

    public async Task<bool> LoadPrivateModeAsync(string coordinatorInstanceId)
    {
        try { return (await collapsedSections.GetAsync()).Contains($"privateChats:{coordinatorInstanceId}"); }
        catch (Exception exception) { LogCollapsedCategoriesLoadFailed(exception); return false; }
    }

    public async Task SavePrivateModeAsync(string coordinatorInstanceId, bool enabled)
    {
        try { await collapsedSections.SetAsync($"privateChats:{coordinatorInstanceId}", enabled); }
        catch (Exception exception) { LogCategoryCollapseSaveFailed(exception, 0); }
    }

    private static string CollapsedCategoryKey(string coordinatorInstanceId, int categoryId) =>
        $"{CollapsedCategoryKeyPrefix}{coordinatorInstanceId}:{categoryId}";

    [LoggerMessage(LogLevel.Error, "Failed to load the muted chats")]
    private partial void LogMutedChatsLoadFailed(Exception exception);

    [LoggerMessage(LogLevel.Error, "Failed to save whether chat {ChatId} is muted")]
    private partial void LogChatMuteSaveFailed(Exception exception, int chatId);

    [LoggerMessage(LogLevel.Error, "Failed to load the colors of the session categories")]
    private partial void LogCategoryColorsLoadFailed(Exception exception);

    [LoggerMessage(LogLevel.Error, "Failed to save the color of session category {CategoryId}")]
    private partial void LogCategoryColorSaveFailed(Exception exception, int categoryId);

    [LoggerMessage(LogLevel.Error, "Failed to load the collapsed session categories")]
    private partial void LogCollapsedCategoriesLoadFailed(Exception exception);

    [LoggerMessage(LogLevel.Error, "Failed to save whether session category {CategoryId} is collapsed")]
    private partial void LogCategoryCollapseSaveFailed(Exception exception, int categoryId);
}
