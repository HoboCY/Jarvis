using Jarvis.Application.Attachments;
using Jarvis.Domain.Attachments;
using Jarvis.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Jarvis.Infrastructure.Attachments;

public sealed class EfAttachmentStore(JarvisDbContext db) : IAttachmentStore
{
    public async Task<IReadOnlyList<Attachment>> ListAsync(
        Guid userId,
        Guid? conversationId,
        int limit,
        CancellationToken cancellationToken)
    {
        var query = db.Attachments
            .AsNoTracking()
            .Where(a => a.UserId == userId);

        if (conversationId is Guid cid && cid != Guid.Empty)
        {
            query = query.Where(a => a.ConversationId == cid);
        }

        return await query
            .OrderByDescending(a => a.CreatedAtMs)
            .Take(limit)
            .ToListAsync(cancellationToken);
    }

    public Task<Attachment?> GetAsync(Guid userId, Guid attachmentId, CancellationToken cancellationToken) =>
        db.Attachments.SingleOrDefaultAsync(a => a.UserId == userId && a.Id == attachmentId, cancellationToken);

    public async Task<IReadOnlyList<Attachment>> GetManyAsync(
        Guid userId,
        IReadOnlyList<Guid> attachmentIds,
        CancellationToken cancellationToken)
    {
        if (attachmentIds.Count == 0)
        {
            return [];
        }

        return await db.Attachments
            .AsNoTracking()
            .Where(a => a.UserId == userId && attachmentIds.Contains(a.Id))
            .ToListAsync(cancellationToken);
    }

    public async Task AddAsync(Attachment attachment, CancellationToken cancellationToken)
    {
        db.Attachments.Add(attachment);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid attachmentId, CancellationToken cancellationToken)
    {
        var deleted = await db.Attachments
            .Where(a => a.UserId == userId && a.Id == attachmentId)
            .ExecuteDeleteAsync(cancellationToken);
        return deleted > 0;
    }
}
