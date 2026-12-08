using CampusEvents.Models;
using CampusEvents.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace CampusEvents.Tests;

public class RegistrationServiceTests
{
	private static FakeTimeProvider FixedClock()
	{
		var clock = new FakeTimeProvider(new DateTimeOffset(2026, 4, 15, 16, 0, 0, TimeSpan.Zero));
		clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("RegistrationUtcMinus4", TimeSpan.FromHours(-4),
			"CEMS UTC-04 test zone", "CEMS UTC-04 test zone"));
		return clock;
	}

	private static async Task<(int eventId, string userA, string userB)> ScenarioAsync(
		IsolatedSqlServerDatabase database, EventStatus status, int capacity, FakeTimeProvider clock)
	{
		await using var db = database.CreateContext();
		var organizer = new ApplicationUser { Id = Guid.NewGuid().ToString("N"), UserName = "organizer@test.local",
			Email = "organizer@test.local", DisplayName = "Test Organizer" };
		var a = new ApplicationUser { Id = Guid.NewGuid().ToString("N"), UserName = "a@test.local",
			Email = "a@test.local", DisplayName = "Test A" };
		var b = new ApplicationUser { Id = Guid.NewGuid().ToString("N"), UserName = "b@test.local",
			Email = "b@test.local", DisplayName = "Test B" };
		db.Users.AddRange(organizer, a, b);
		var category = new Category { Name = "Concurrency Test Category" };
		db.Categories.Add(category);
		await db.SaveChangesAsync();
		var start = clock.GetLocalNow().DateTime.AddDays(1);
		var item = new Event { Title = "Capacity Test Event", Description = "Current Registration test",
			Location = "Library Room", CategoryId = category.Id, OrganizerId = organizer.Id,
			Status = status, StartDateTime = start, EndDateTime = start.AddHours(2), Capacity = capacity,
			CreatedAt = clock.GetLocalNow().DateTime };
		db.Events.Add(item);
		await db.SaveChangesAsync();
		return (item.Id, a.Id, b.Id);
	}

	[Fact]
	public async Task DraftEvent_IsUnavailable()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var clock = FixedClock();
		var (eventId, userA, _) = await ScenarioAsync(database, EventStatus.Draft, 2, clock);
		await using var db = database.CreateContext();
		var result = await new RegistrationService(db, clock).TryRegisterAsync(userA, eventId);
		Assert.Equal(RegistrationAttemptStatus.Unavailable, result);
		Assert.Equal(0, await db.Registrations.CountAsync());
	}

	[Fact]
	public async Task SameUser_CannotRegisterTwice()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var clock = FixedClock();
		var (eventId, userA, _) = await ScenarioAsync(database, EventStatus.Published, 2, clock);
		await using (var first = database.CreateContext())
			Assert.Equal(RegistrationAttemptStatus.Success,
				await new RegistrationService(first, clock).TryRegisterAsync(userA, eventId));
		await using (var second = database.CreateContext())
			Assert.Equal(RegistrationAttemptStatus.Duplicate,
				await new RegistrationService(second, clock).TryRegisterAsync(userA, eventId));
		await using var check = database.CreateContext();
		Assert.Equal(2, await check.Registrations.CountAsync(r => r.UserId == userA && r.EventId == eventId)); // CI gate demo: intentionally wrong, never merge
	}

	[Fact]
	public async Task CompetingRequests_ForLastSeat_OnlyOnePersists()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var clock = FixedClock();
		var (eventId, userA, userB) = await ScenarioAsync(database, EventStatus.Published, 1, clock);
		var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		async Task<RegistrationAttemptStatus> AttemptAsync(string userId)
		{
			await gate.Task;
			await using var db = database.CreateContext();
			return await new RegistrationService(db, clock).TryRegisterAsync(userId, eventId);
		}
		var first = AttemptAsync(userA);
		var second = AttemptAsync(userB);
		gate.SetResult(true);
		var outcomes = await Task.WhenAll(first, second);
		Assert.Equal(1, outcomes.Count(x => x == RegistrationAttemptStatus.Success));
		Assert.Equal(1, outcomes.Count(x => x == RegistrationAttemptStatus.Full));
		await using var verify = database.CreateContext();
		var count = await verify.Registrations.CountAsync(r => r.EventId == eventId);
		var capacity = await verify.Events.Where(e => e.Id == eventId).Select(e => e.Capacity).SingleAsync();
		Assert.Equal(1, count);
		Assert.True(count <= capacity);
	}

	// Lesson 7 exercise: a Cancelled Event is excluded like a Draft.
	[Fact]
	public async Task CancelledEvent_IsUnavailable()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var clock = FixedClock();
		var (eventId, userA, _) = await ScenarioAsync(database, EventStatus.Cancelled, 2, clock);
		await using var db = database.CreateContext();
		var result = await new RegistrationService(db, clock).TryRegisterAsync(userA, eventId);
		Assert.Equal(RegistrationAttemptStatus.Unavailable, result);
		await using var check = database.CreateContext();
		Assert.Equal(0, await check.Registrations.CountAsync(r => r.EventId == eventId));
	}

	// Lesson 7 exercise: registration exactly at the scheduled start is too late (strict StartDateTime > now).
	[Fact]
	public async Task ExactStart_RegistrationIsUnavailable()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var clock = FixedClock();
		var (eventId, userA, _) = await ScenarioAsync(database, EventStatus.Published, 2, clock);
		await using (var setup = database.CreateContext())
		{
			var item = await setup.Events.SingleAsync(e => e.Id == eventId);
			item.StartDateTime = clock.GetLocalNow().DateTime;
			item.EndDateTime = item.StartDateTime.AddHours(2);
			await setup.SaveChangesAsync();
		}
		await using var db = database.CreateContext();
		var result = await new RegistrationService(db, clock).TryRegisterAsync(userA, eventId);
		Assert.Equal(RegistrationAttemptStatus.Unavailable, result);
		await using var check = database.CreateContext();
		Assert.Equal(0, await check.Registrations.CountAsync(r => r.EventId == eventId));
	}

	// Lesson 7 exercise: the database itself rejects a duplicate pair, a missing Event, and deleting a referenced Event.
	[Fact]
	public async Task Database_EnforcesRegistrationConstraints()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var clock = FixedClock();
		var (eventId, userA, _) = await ScenarioAsync(database, EventStatus.Published, 2, clock);
		var now = clock.GetLocalNow().DateTime;
		await using (var seed = database.CreateContext())
		{
			seed.Registrations.Add(new Registration { UserId = userA, EventId = eventId, CreatedAt = now });
			await seed.SaveChangesAsync();
		}

		await using (var duplicate = database.CreateContext())
		{
			duplicate.Registrations.Add(new Registration { UserId = userA, EventId = eventId, CreatedAt = now });
			await Assert.ThrowsAsync<DbUpdateException>(() => duplicate.SaveChangesAsync());
		}

		await using (var missingEvent = database.CreateContext())
		{
			missingEvent.Registrations.Add(new Registration { UserId = userA, EventId = int.MaxValue, CreatedAt = now });
			await Assert.ThrowsAsync<DbUpdateException>(() => missingEvent.SaveChangesAsync());
		}

		await using (var deleteParent = database.CreateContext())
		{
			deleteParent.Events.Remove(await deleteParent.Events.SingleAsync(e => e.Id == eventId));
			await Assert.ThrowsAsync<DbUpdateException>(() => deleteParent.SaveChangesAsync());
		}

		await using var verify = database.CreateContext();
		Assert.Equal(1, await verify.Registrations.CountAsync());
		Assert.True(await verify.Events.AnyAsync(e => e.Id == eventId));
	}
}
