using Jarvis.Application.Email;
using Jarvis.Domain.Email;
using Jarvis.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Jarvis.Infrastructure.Email;

public sealed class EfEmailConnectionStore(
    JarvisDbContext db,
    TimeProvider timeProvider) : IEmailConnectionStore
{
    public async Task<StoredEmailConnection?> GetActiveAsync(
        Guid userId,
        EmailProviderKind provider,
        CancellationToken cancellationToken)
    {
        var domainProvider = ToDomain(provider);
        var entity = await db.EmailConnections
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.UserId == userId
                    && item.Provider == domainProvider
                    && item.Status == EmailConnectionStatus.Connected,
                cancellationToken);
        return entity is null ? null : Map(entity);
    }

    public async Task<IReadOnlyList<StoredEmailConnection>> ListActiveAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var entities = await db.EmailConnections
            .AsNoTracking()
            .Where(item => item.UserId == userId && item.Status == EmailConnectionStatus.Connected)
            .OrderBy(item => item.Provider)
            .ToListAsync(cancellationToken);
        return entities.Select(Map).ToArray();
    }

    public async Task<StoredEmailConnection> UpsertAsync(
        Guid userId,
        EmailProviderKind provider,
        string displayAddress,
        string protectedRefreshToken,
        string scopes,
        CancellationToken cancellationToken)
    {
        var domainProvider = ToDomain(provider);
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var existing = await db.EmailConnections
            .SingleOrDefaultAsync(
                item => item.UserId == userId && item.Provider == domainProvider,
                cancellationToken);

        if (existing is null)
        {
            var created = EmailConnection.Create(
                Guid.CreateVersion7(),
                userId,
                domainProvider,
                displayAddress,
                protectedRefreshToken,
                scopes,
                nowMs);
            db.EmailConnections.Add(created);
            await db.SaveChangesAsync(cancellationToken);
            return Map(created);
        }

        existing.Reconnect(displayAddress, protectedRefreshToken, scopes, nowMs);
        await db.SaveChangesAsync(cancellationToken);
        return Map(existing);
    }

    public async Task<bool> DisconnectAsync(
        Guid userId,
        EmailProviderKind provider,
        CancellationToken cancellationToken)
    {
        var domainProvider = ToDomain(provider);
        var existing = await db.EmailConnections
            .SingleOrDefaultAsync(
                item => item.UserId == userId && item.Provider == domainProvider,
                cancellationToken);
        if (existing is null || existing.Status == EmailConnectionStatus.Revoked)
        {
            return false;
        }

        existing.Disconnect(timeProvider.GetUtcNow().ToUnixTimeMilliseconds());
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static EmailProvider ToDomain(EmailProviderKind provider) => provider switch
    {
        EmailProviderKind.Outlook => EmailProvider.Outlook,
        EmailProviderKind.Gmail => EmailProvider.Gmail,
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    private static EmailProviderKind FromDomain(EmailProvider provider) => provider switch
    {
        EmailProvider.Outlook => EmailProviderKind.Outlook,
        EmailProvider.Gmail => EmailProviderKind.Gmail,
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    private static StoredEmailConnection Map(EmailConnection entity) => new(
        entity.Id,
        entity.UserId,
        FromDomain(entity.Provider),
        entity.DisplayAddress,
        entity.ProtectedRefreshToken,
        entity.Scopes,
        entity.ConnectedAtMs);
}
