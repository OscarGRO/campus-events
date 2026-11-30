using CampusEvents.Data;
using CampusEvents.Models;
using Microsoft.EntityFrameworkCore;

namespace CampusEvents.Services;

/// <summary>
/// The single Event-row lock protocol shared by every writer whose decision depends on mutable Event state
/// (Register, capacity Edit, Draft Delete, Publish, Organizer/Administrator Cancel, Registration Cancel).
/// A transaction must already be open; the lock is held until that transaction commits or rolls back.
/// </summary>
public static class EventWriteLock
{
	public static Task<Event?> LoadAsync(ApplicationDbContext context, int eventId)
	{
		return context.Events.FromSqlInterpolated($@"
			SELECT * FROM [Events] WITH (UPDLOCK, HOLDLOCK)
			WHERE [Id] = {eventId}").SingleOrDefaultAsync();
	}
}
