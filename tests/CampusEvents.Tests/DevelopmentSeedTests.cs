using CampusEvents.Data;
using CampusEvents.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace CampusEvents.Tests;

public class DevelopmentSeedTests
{
	private const string SeedOrganizerId = "seed-organizer-001";

	private static FakeTimeProvider FixedClock()
	{
		var clock = new FakeTimeProvider(new DateTimeOffset(2026, 4, 15, 16, 0, 0, TimeSpan.Zero));
		var zone = TimeZoneInfo.CreateCustomTimeZone(
			"CemsFixedUtcMinus4", TimeSpan.FromHours(-4), "CEMS fixed UTC-04 test zone",
			"CEMS fixed UTC-04 test zone");
		clock.SetLocalTimeZone(zone);
		return clock;
	}

	[Theory]
	[InlineData(false, false, 6, 6)]
	[InlineData(true, false, 7, 6)]
	[InlineData(false, true, 6, 6)]
	public async Task SeedAsync_IsIdempotentWithEmptyAndPartialDevelopmentData(
		bool includeUnrelatedEvent,
		bool includeExistingSample,
		int expectedTotalEvents,
		int expectedSeedEvents)
	{
		var clock = FixedClock();
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();

		if (includeUnrelatedEvent || includeExistingSample)
		{
			await using var arrange = database.CreateContext();
			var academic = new Category { Name = "Academic" };
			var organizer = new ApplicationUser
			{
				Id = includeExistingSample ? SeedOrganizerId : "unrelated-organizer",
				DisplayName = includeExistingSample ? "Campus Events Office" : "Another Organizer"
			};
			arrange.Categories.Add(academic);
			arrange.Users.Add(organizer);
			await arrange.SaveChangesAsync();

			if (includeUnrelatedEvent)
			{
				var start = clock.GetLocalNow().DateTime.AddDays(4);
				arrange.Events.Add(new Event
				{
					Title = "Unrelated event that must not suppress samples",
					Description = "Pre-existing unrelated Event",
					Location = "Campus",
					StartDateTime = start,
					EndDateTime = start.AddHours(1),
					Capacity = 20,
					Status = EventStatus.Published,
					CreatedAt = clock.GetLocalNow().DateTime,
					CategoryId = academic.Id,
					OrganizerId = organizer.Id
				});
			}
			else
			{
				var start = clock.GetLocalNow().DateTime.AddDays(4);
				arrange.Events.Add(new Event
				{
					Title = "Library Research Night",
					Description = "Existing sample data must remain unchanged.",
					Location = "Original location",
					StartDateTime = start,
					EndDateTime = start.AddHours(1),
					Capacity = 30,
					Status = EventStatus.Published,
					CreatedAt = clock.GetLocalNow().DateTime,
					CategoryId = academic.Id,
					OrganizerId = organizer.Id
				});
			}

			await arrange.SaveChangesAsync();
		}

		for (int run = 0; run < 2; run++)
		{
			await using var seedContext = database.CreateContext();
			await DbInitializer.SeedAsync(seedContext, clock);
		}

		await using var verify = database.CreateContext();
		Assert.Equal(3, await verify.Categories.CountAsync());
		Assert.Equal(1, await verify.Users.CountAsync(user => user.Id == SeedOrganizerId));
		Assert.Equal(expectedSeedEvents,
			await verify.Events.CountAsync(eventItem => eventItem.OrganizerId == SeedOrganizerId));
		Assert.Equal(expectedTotalEvents, await verify.Events.CountAsync());

		if (includeUnrelatedEvent)
		{
			Assert.Equal(1, await verify.Events.CountAsync(
				eventItem => eventItem.Title == "Unrelated event that must not suppress samples"));
		}

		if (includeExistingSample)
		{
			Assert.Equal("Original location", await verify.Events
				.Where(eventItem => eventItem.Title == "Library Research Night")
				.Select(eventItem => eventItem.Location)
				.SingleAsync());
		}
	}
}
