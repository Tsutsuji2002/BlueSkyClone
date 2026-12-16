using BSkyClone.Models;
using Microsoft.EntityFrameworkCore;

namespace BSkyClone.Repositories;

public class UserRepository : Repository<User>, IUserRepository
{
    public UserRepository(BSkyDbContext context) : base(context)
    {
    }

    public async Task<IEnumerable<User>> GetByDidsAsync(IEnumerable<string> dids)
    {
        var normalizedDids = dids.Select(d => d.ToLowerInvariant()).Distinct().ToList();
        return await _dbSet
            .Include(u => u.UserSetting)
            .Include(u => u.ProfileLinks)
            .Where(u => !string.IsNullOrEmpty(u.Did) && normalizedDids.Contains(u.Did))
            .ToListAsync();
    }

    public async Task<User?> GetByEmailAsync(string email)
    {
        return await _dbSet
            .Include(u => u.UserSetting)
            .Include(u => u.ProfileLinks)
            .FirstOrDefaultAsync(u => EF.Functions.Collate(u.Email, "SQL_Latin1_General_CP1_CS_AS") == email);
    }

    public async Task<User?> GetByHandleAsync(string handle)
    {
        if (string.IsNullOrEmpty(handle)) return null;
        var normalized = handle.ToLowerInvariant();
        return await _dbSet
            .Include(u => u.UserSetting)
            .Include(u => u.ProfileLinks)
            .FirstOrDefaultAsync(u => u.Handle.ToLower() == normalized || u.Username.ToLower() == normalized);
    }

    public async Task<User?> GetByUsernameAsync(string username)
    {
        return await _dbSet
            .Include(u => u.UserSetting)
            .Include(u => u.ProfileLinks)
            .FirstOrDefaultAsync(u => u.Username == username);
    }

    public async Task<User?> GetByDidAsync(string did)
    {
        if (string.IsNullOrEmpty(did)) return null;
        var normalized = did.ToLowerInvariant();
        return await _dbSet
            .Include(u => u.UserSetting)
            .Include(u => u.ProfileLinks)
            .FirstOrDefaultAsync(u => u.Did.ToLower() == normalized);
    }

    public override async Task<User?> GetByIdAsync(Guid id)
    {
        return await _dbSet
            .Include(u => u.UserSetting)
            .Include(u => u.ProfileLinks)
            .FirstOrDefaultAsync(u => u.Id == id);
    }
}
