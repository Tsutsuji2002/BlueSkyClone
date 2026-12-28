using BSkyClone.DTOs;
using BSkyClone.Models;

namespace BSkyClone.Services;

public interface IUserService
{
    Task<User?> GetUserByIdAsync(Guid id);
    Task<IEnumerable<User>> GetUsersByIdsAsync(IEnumerable<Guid> userIds);
    Task<User?> GetUserByHandleAsync(string handle);
    Task<User?> GetUserByUsernameAsync(string username);
    Task<User?> GetUserByDidAsync(string did);
    Task<User> UpdateProfileAsync(Guid userId, UpdateProfileRequest request);
    Task<User> SetLiveStatusAsync(Guid userId, SetLiveStatusRequest request);
    Task<User> ClearLiveStatusAsync(Guid userId);
    Task<User> UpdateAccountAsync(Guid userId, UpdateAccountRequest request);
    Task<UserSetting> UpdateSettingsAsync(Guid userId, UserSettingDto request);
    Task<UserSetting> GetSettingsAsync(Guid userId);
    Task<UserSetting> SyncSettingsFromAtProtoAsync(Guid userId, string? token = null, System.Threading.CancellationToken ct = default);
    Task<bool> PushSettingsToAtProtoAsync(Guid userId, UserSetting settings, UserSettingDto changedFields, System.Threading.CancellationToken ct = default);
    Task<FollowUserResultDto> FollowUserAsync(Guid followerId, Guid followingId);
    Task<bool> UnfollowUserAsync(Guid followerId, Guid followingId);
    Task<bool> IsFollowingAsync(Guid followerId, Guid followingId);
    Task<UserFollow?> GetFollowAsync(Guid followerId, Guid followingId);
    Task<(List<User> Users, string? Cursor)> GetFollowersAsync(string actor, int limit = 50, string? cursor = null, Guid? viewerId = null);
    Task<(List<User> Users, string? Cursor)> GetFollowingAsync(string actor, int limit = 50, string? cursor = null, Guid? viewerId = null);

    Task<bool> BlockUserAsync(Guid userId, Guid blockedUserId);
    Task<bool> UnblockUserAsync(Guid userId, Guid blockedUserId);
    Task<bool> IsBlockedAsync(Guid userId, Guid potentialBlockedUserId); // Did userId block potential?
    Task<bool> IsBlockedByAsync(Guid userId, Guid potentialBlockerId); // Did potential block userId?
    Task<BlockedAccount?> GetBlockAsync(Guid userId, Guid blockedUserId);
    Task<bool> MuteUserAsync(Guid userId, Guid mutedUserId);
    Task<MutedByListDto?> GetMutingListAsync(Guid viewerId, Guid targetUserId);
    Task<bool> UnmuteUserAsync(Guid userId, Guid mutedUserId);
    Task<bool> IsMutedAsync(Guid userId, Guid potentialMutedUserId);
    Task<bool> HideRepostsAsync(Guid userId, Guid targetUserId);
    Task<bool> ShowRepostsAsync(Guid userId, Guid targetUserId);
    Task<bool> IsRepostsHiddenAsync(Guid userId, Guid targetUserId);
    Task<List<Guid>> GetHiddenRepostUserIdsAsync(Guid userId);
    Task<(List<User> Users, string? Cursor)> GetMutedUsersAsync(Guid userId, int limit = 50, string? cursor = null);
    Task<(List<User> Users, string? Cursor)> GetBlockedUsersAsync(Guid userId, int limit = 50, string? cursor = null);
    Task<List<User>> SearchUsersAsync(string query, int limit = 10);
    Task<IEnumerable<User>> SearchActorsRemoteAsync(string query, string token, int skip = 0, int take = 20, Guid? viewerId = null);
    Task<List<MutedWord>> GetMutedWordsAsync(Guid userId, System.Threading.CancellationToken ct = default);
    Task<MutedWord> AddMutedWordAsync(Guid userId, string word, string behavior, string targets = "content", DateTime? expiresAt = null, bool excludeFollowing = false);
    Task<bool> DeleteMutedWordAsync(Guid userId, int mutedWordId);
    Task<List<string>> GetSelectedInterestsAsync(Guid userId);
    Task SaveSelectedInterestsAsync(Guid userId, List<string> interests);
    Task<bool> VerifyDomainAsync(Guid userId, string? handle = null);
    Task<bool> UpdateHandleAsync(Guid userId, string newHandle);
    Task<(User? User, UserRelationshipStatusDto? Status)> ResolveRemoteProfileAsync(string identifier, string? token = null, Guid? viewerId = null);
    Task ProcessRemoteFollowAsync(string followerDid, string followedDid);
    Task<Dictionary<Guid, UserRelationshipStatusDto>> GetInteractionStatusesAsync(Guid viewerId, IEnumerable<Guid> targetIds, bool refreshRemote = true);
    /// <summary>Looks up relationship status for a list of remote DIDs (used by reposted-by/liked-by endpoints).</summary>
    Task<Dictionary<string, UserRelationshipStatusDto>> GetInteractionStatusesByDidsAsync(Guid viewerId, IEnumerable<string> dids);
    Task<List<User>> GetProfilesAsync(IEnumerable<string> actors, Guid? viewerId = null);

    Task<(List<UserDto> Users, string? Cursor)> GetRemoteFollowersDtosAsync(string actor, int limit = 50, string? cursor = null, Guid? viewerId = null, bool shallow = false);
    Task<(List<UserDto> Users, string? Cursor)> GetRemoteFollowingDtosAsync(string actor, int limit = 50, string? cursor = null, Guid? viewerId = null, bool shallow = false);
    Task<User?> ResolveStubRemoteProfileAsync(System.Text.Json.JsonElement profileElement, Dictionary<string, User> existingUsers, bool complete = true, Guid? viewerId = null, bool mergeDuplicates = true);
    Task<List<User>> GetSuggestedUsersAsync(int limit = 10, Guid? viewerId = null);
    Task SyncMutedWordsWithAtProtoAsync(Guid userId);
    Task SyncRelationshipStatusWithAtProtoAsync(Guid viewerId, User targetUser, System.Text.Json.JsonElement viewerProp);
    Task<bool> MergeDuplicateUsersAsync(string did);
    Task<bool> MergeDuplicateUsersBatchAsync(IEnumerable<string> dids);
    Task<string?> GetOrRefreshBlueskyTokenAsync(Guid userId, bool forceRefresh = false, System.Threading.CancellationToken ct = default);
    Task<string?> GetResolvedPdsAsync(string did, bool forceRefresh = false);
    Task<ProxyResponse> GetPreferencesRawAsync(string did, string token);
    void BackgroundRefreshIfNeeded(Guid userId, string currentToken);
}
