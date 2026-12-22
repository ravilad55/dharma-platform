using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <summary>A row of <c>admin_password_credentials</c>. The password itself is never stored.</summary>
public sealed class AdminPasswordCredentialRecord
{
    public Guid UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string NormalizedUsername { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset PasswordChangedAt { get; set; }
}

public sealed class EfPasswordCredentialStore(DharmaDbContext dbContext) : IPasswordCredentialStore
{
    public async Task<PasswordCredential?> GetByNormalizedUsernameAsync(string normalizedUsername, CancellationToken cancellationToken) =>
        (await dbContext.AdminPasswordCredentials.AsNoTracking().SingleOrDefaultAsync(x => x.NormalizedUsername == normalizedUsername, cancellationToken)) is { } record
            ? ToDomain(record)
            : null;

    public async Task<PasswordCredential?> GetByUserIdAsync(Guid userId, CancellationToken cancellationToken) =>
        (await dbContext.AdminPasswordCredentials.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId, cancellationToken)) is { } record
            ? ToDomain(record)
            : null;

    public async Task SaveAsync(PasswordCredential credential, CancellationToken cancellationToken)
    {
        var record = await dbContext.AdminPasswordCredentials.SingleOrDefaultAsync(x => x.UserId == credential.UserId, cancellationToken);
        if (record is null)
        {
            dbContext.AdminPasswordCredentials.Add(new AdminPasswordCredentialRecord
            {
                UserId = credential.UserId,
                Username = credential.Username,
                NormalizedUsername = credential.NormalizedUsername,
                PasswordHash = credential.PasswordHash,
                CreatedAt = credential.CreatedAt,
                UpdatedAt = credential.UpdatedAt,
                PasswordChangedAt = credential.PasswordChangedAt
            });
        }
        else
        {
            // The username is fixed once assigned; only the hash and its timestamps change.
            record.PasswordHash = credential.PasswordHash;
            record.UpdatedAt = credential.UpdatedAt;
            record.PasswordChangedAt = credential.PasswordChangedAt;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static PasswordCredential ToDomain(AdminPasswordCredentialRecord record) => new()
    {
        UserId = record.UserId,
        Username = record.Username,
        NormalizedUsername = record.NormalizedUsername,
        PasswordHash = record.PasswordHash,
        CreatedAt = record.CreatedAt,
        UpdatedAt = record.UpdatedAt,
        PasswordChangedAt = record.PasswordChangedAt
    };
}
