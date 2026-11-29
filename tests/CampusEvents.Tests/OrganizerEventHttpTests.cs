using System.Net;
using System.Text.RegularExpressions;
using CampusEvents.Data;
using CampusEvents.Models;
using CampusEvents.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace CampusEvents.Tests;

public partial class OrganizerEventHttpTests
{
	private const string OwnerEmail = "owner@example.test";
	private const string OtherEmail = "other@example.test";
	private const string ParticipantEmail = "participant@example.test";
	private const string Password = "CampusTestPassword1!";

	private static FakeTimeProvider FixedClock()
	{
		var clock = new FakeTimeProvider(new DateTimeOffset(2026, 4, 15, 16, 0, 0, TimeSpan.Zero));
		clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("CemsFixedUtcMinus4", TimeSpan.FromHours(-4),
			"CEMS fixed UTC-04 test zone", "CEMS fixed UTC-04 test zone"));
		return clock;
	}

	// Lesson 9: accepts any TimeProvider, optional extra settings and test services. Its default account-form
	// budget is generous so ordinary sign-ins in a test never meet the production-style rate limit.
	private static WebApplicationFactory<Program> CreateHost(IsolatedSqlServerDatabase database, TimeProvider clock,
		IDictionary<string, string?>? settings = null, Action<IServiceCollection>? configureServices = null)
	{
		var values = new Dictionary<string, string?>
		{
			["ConnectionStrings:DefaultConnection"] = database.ConnectionString,
			["RateLimiting:AccountPost:PermitLimit"] = "1000"
		};
		foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
		{
			values[key] = value;
		}

		return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
		{
			builder.UseEnvironment("Testing");
			foreach (var (key, value) in values)
			{
				builder.UseSetting(key, value);
			}

			// Resolve the application content root for the integration-test host.
			string solutionRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
			builder.UseContentRoot(Path.Combine(solutionRoot, "src", "CampusEvents"));
			builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(values));
			builder.ConfigureTestServices(services =>
			{
				services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
				services.RemoveAll<ApplicationDbContext>();
				services.AddDbContext<ApplicationDbContext>(options => options.UseSqlServer(database.ConnectionString));
				services.RemoveAll<TimeProvider>();
				services.AddSingleton<TimeProvider>(clock);
				configureServices?.Invoke(services);
			});
		});
	}

	private static HttpClient Browser(WebApplicationFactory<Program> host)
	{
		return host.CreateClient(new WebApplicationFactoryClientOptions
		{
			AllowAutoRedirect = false,
			HandleCookies = true,
			BaseAddress = new Uri("https://localhost")
		});
	}

	private static Uri Location(HttpResponseMessage response)
	{
		Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
		var raw = Assert.IsType<Uri>(response.Headers.Location);
		var destination = raw.IsAbsoluteUri
			? raw : new Uri(new Uri("https://localhost"), raw);
		Assert.Equal("https", destination.Scheme);
		Assert.Equal("localhost", destination.Host);
		return destination;
	}

	private static async Task<string> FormTokenAsync(HttpClient browser, string path)
	{
		var response = await browser.GetAsync(path);
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		var html = await response.Content.ReadAsStringAsync();
		var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
		Assert.True(match.Success, "Expected the server-rendered antiforgery token.");
		return WebUtility.HtmlDecode(match.Groups[1].Value);
	}

	private static async Task SignInAsync(HttpClient browser, string email)
	{
		var token = await FormTokenAsync(browser, "/Account/Login");
		var post = new Dictionary<string, string>
		{
			["Email"] = email,
			["Password"] = Password,
			["ReturnUrl"] = "/Events/Manage",
			["__RequestVerificationToken"] = token
		};
		var response = await browser.PostAsync("/Account/Login", new FormUrlEncodedContent(post));
		Assert.Equal("/Events/Manage", Location(response).AbsolutePath);
		Assert.True(response.Headers.TryGetValues("Set-Cookie", out var cookies));
		Assert.Contains(".AspNetCore.Identity.Application", string.Join(";", cookies!));
	}

	private static async Task<(string ownerId, string otherId)> AccountsAsync(WebApplicationFactory<Program> host)
	{
		using var scope = host.Services.CreateScope();
		var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
		var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
		var role = await roles.CreateAsync(new IdentityRole(RoleNames.Organizer));
		Assert.True(role.Succeeded);

		async Task<ApplicationUser> Add(string email, bool organizer)
		{
			var user = new ApplicationUser
			{
				UserName = email, Email = email, DisplayName = email
			};
			var created = await users.CreateAsync(user, Password);
			Assert.True(created.Succeeded);
			if (organizer)
			{
				var assigned = await users.AddToRoleAsync(user, RoleNames.Organizer);
				Assert.True(assigned.Succeeded);
			}
			return user;
		}

		var owner = await Add(OwnerEmail, true);
		var other = await Add(OtherEmail, true);
		await Add(ParticipantEmail, false); // Authenticated baseline: no Participant role.
		return (owner.Id, other.Id);
	}

	private static async Task<int> CategoryAsync(IsolatedSqlServerDatabase database)
	{
		await using var db = database.CreateContext();
		var category = new Category { Name = "Academic" };
		db.Categories.Add(category);
		await db.SaveChangesAsync();
		return category.Id;
	}

	private static async Task<int> EventAsync(
		IsolatedSqlServerDatabase database, int categoryId,
		string ownerId, string title, EventStatus status)
	{
		await using var db = database.CreateContext();
		var item = new Event
		{
			Title = title, Description = "Existing description",
			Location = "Library Room 7", CategoryId = categoryId,
			StartDateTime = new DateTime(2026, 5, 1, 10, 0, 0),
			EndDateTime = new DateTime(2026, 5, 1, 12, 0, 0),
			Capacity = 30, CreatedAt = new DateTime(2026, 4, 1, 9, 0, 0),
			OrganizerId = ownerId, Status = status
		};
		db.Events.Add(item);
		await db.SaveChangesAsync();
		return item.Id;
	}

	private static Dictionary<string, string> ValidFields(int categoryId, string token)
	{
		return new Dictionary<string, string>
		{
			["Title"] = "Robotics Workshop",
			["Description"] = "Hands-on lab",
			["CategoryId"] = categoryId.ToString(),
			["Location"] = "Engineering Hall",
			["StartDateTime"] = "2026-05-08T10:00",
			["EndDateTime"] = "2026-05-08T12:00",
			["Capacity"] = "40",
			["__RequestVerificationToken"] = token
		};
	}

	private static async Task<HttpResponseMessage> SendFormAsync(
		HttpClient browser, string path, Dictionary<string, string> fields)
	{
		return await browser.PostAsync(path, new FormUrlEncodedContent(fields));
	}

	private static async Task<Event> ReadEventAsync(IsolatedSqlServerDatabase database, int id)
	{
		await using var db = database.CreateContext();
		return await db.Events.AsNoTracking().SingleAsync(e => e.Id == id);
	}

	private static string[] EventFields(Event item) => new[]
	{
		item.Title, item.Description, item.Location,
		item.CategoryId.ToString(), item.StartDateTime.ToString("O"),
		item.EndDateTime.ToString("O"), item.Capacity.ToString(),
		item.OrganizerId, item.Status.ToString(), item.CreatedAt.ToString("O")
	};

	[Fact]
	public async Task Manage_RealRoleAndOwnerScoping_IsEnforced()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, otherId) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		await EventAsync(database, category, ownerId, "My Draft", EventStatus.Draft);
		await EventAsync(database, category, ownerId, "My Published", EventStatus.Published);
		await EventAsync(database, category, ownerId, "My Cancelled", EventStatus.Cancelled);
		await EventAsync(database, category, otherId, "Private Rival Draft", EventStatus.Draft);
		using var anonymous = Browser(host);
		Assert.Equal("/Account/Login", Location(await anonymous.GetAsync("/Events/Manage")).AbsolutePath);

		using var participant = Browser(host);
		await SignInAsync(participant, ParticipantEmail);
		// For this conventional MVC page, cookie authorization redirects to AccessDenied.
		var denied = Location(await participant.GetAsync("/Events/Manage"));
		Assert.Equal("/Account/AccessDenied", denied.AbsolutePath);

		using var organizer = Browser(host);
		await SignInAsync(organizer, OwnerEmail);
		var result = await organizer.GetAsync("/Events/Manage");
		Assert.Equal(HttpStatusCode.OK, result.StatusCode);
		var html = await result.Content.ReadAsStringAsync();
		Assert.Contains("My Draft", html);
		Assert.Contains("My Published", html);
		Assert.Contains("My Cancelled", html);
		Assert.DoesNotContain("Private Rival Draft", html);
	}

	[Fact]
	public async Task Create_ValidPost_ForcesAuthenticatedOwnerAndDraft()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var clock = FixedClock();
		using var host = CreateHost(database, clock);
		var (ownerId, otherId) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var existing = await EventAsync(database, category, otherId, "Unrelated Event", EventStatus.Draft);
		var before = EventFields(await ReadEventAsync(database, existing));
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);
		var fields = ValidFields(category, await FormTokenAsync(browser, "/Events/Create"));
		fields["OrganizerId"] = otherId; // Forged fields must not bind to EventInputModel.
		fields["Status"] = "Published";
		fields["CreatedAt"] = "2000-01-01T00:00:00";
		var result = await SendFormAsync(browser, "/Events/Create", fields);
		Assert.Equal("/Events/Manage", Location(result).AbsolutePath); // PRG
		await using var db = database.CreateContext();
		var created = await db.Events.AsNoTracking()
			.SingleAsync(e => e.Title == "Robotics Workshop");
		Assert.Equal(ownerId, created.OrganizerId);
		Assert.Equal(EventStatus.Draft, created.Status);
		Assert.Equal(clock.GetLocalNow().DateTime, created.CreatedAt);
		Assert.Equal(40, created.Capacity);
		Assert.Equal(category, created.CategoryId);
		Assert.Equal(2, await db.Events.CountAsync());
		Assert.Equal(before, EventFields(await ReadEventAsync(database, existing)));
	}

	[Theory]
	[InlineData("required")]
	[InlineData("whitespace")]
	[InlineData("time")]
	[InlineData("capacity")]
	[InlineData("category")]
	public async Task Create_InvalidInput_RedisplaysFormWithoutWrite(string invalid)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, _) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var sentinel = await EventAsync(database, category, ownerId, "Stable Existing Draft", EventStatus.Draft);
		var snapshot = EventFields(await ReadEventAsync(database, sentinel));
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);
		var fields = ValidFields(category, await FormTokenAsync(browser, "/Events/Create"));
		switch (invalid)
		{
			case "required": fields["Title"] = ""; break;
			case "whitespace": fields["Title"] = "   "; break;
			case "time": fields["EndDateTime"] = "2026-05-08T09:00"; break;
			case "capacity": fields["Capacity"] = "0"; break;
			case "category": fields["CategoryId"] = "999999"; break;
		}
		var result = await SendFormAsync(browser, "/Events/Create", fields);
		Assert.Equal(HttpStatusCode.OK, result.StatusCode);
		var html = await result.Content.ReadAsStringAsync();
		Assert.Contains("Engineering Hall", html); // Submitted valid input retained.
		Assert.Contains("Academic", html); // Options rebuilt.
		Assert.Contains("validation-summary", html);
		Assert.Contains(invalid switch
		{
			"required" => "Title",
			"whitespace" => "Title",
			"time" => "End date and time must be after",
			"capacity" => "Capacity must be greater than zero",
			_ => "Select an existing Category"
		}, html);
		await using var db = database.CreateContext();
		Assert.Equal(1, await db.Events.CountAsync());
		Assert.Equal(snapshot, EventFields(await ReadEventAsync(database, sentinel)));
	}

	[Theory]
	[InlineData("foreign")]
	[InlineData("cancelled")]
	public async Task Edit_ForeignOrIneligibleEvent_DoesNotMutate(string kind)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, otherId) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var id = await EventAsync(database, category, kind == "foreign" ? otherId : ownerId, "Protected Original Event",
			kind == "cancelled" ? EventStatus.Cancelled : EventStatus.Draft);
		var snapshot = EventFields(await ReadEventAsync(database, id));
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);

		var get = await browser.GetAsync($"/Events/Edit/{id}");
		if (kind == "foreign") Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
		else Assert.Equal("/Events/Manage", Location(get).AbsolutePath);

		var fields = ValidFields(category, await FormTokenAsync(browser, "/Events/Create"));
		fields["Title"] = "Forged Update";
		fields["OrganizerId"] = ownerId;
		fields["Status"] = "Draft";
		var post = await SendFormAsync(browser, $"/Events/Edit/{id}", fields);
		if (kind == "foreign") Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
		else Assert.Equal("/Events/Manage", Location(post).AbsolutePath);

		Assert.Equal(snapshot, EventFields(await ReadEventAsync(database, id)));
	}

	[Fact]
	public async Task Edit_OwnedDraft_ValidAndInvalidPosts_PreserveBoundaries()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, otherId) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var id = await EventAsync(database, category, ownerId, "Original Draft", EventStatus.Draft);
		var unrelated = await EventAsync(database, category, otherId, "Other Draft", EventStatus.Draft);
		var unrelatedBefore = EventFields(await ReadEventAsync(database, unrelated));
		var initial = await ReadEventAsync(database, id);
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);
		var token = await FormTokenAsync(browser, $"/Events/Edit/{id}");
		var fields = ValidFields(category, token);
		fields["Title"] = "Saved Draft Update";
		fields["OrganizerId"] = otherId;
		fields["Status"] = "Published";
		var saved = await SendFormAsync(browser, $"/Events/Edit/{id}", fields);
		Assert.Equal("/Events/Manage", Location(saved).AbsolutePath);
		var persisted = await ReadEventAsync(database, id);
		Assert.Equal("Saved Draft Update", persisted.Title);
		Assert.Equal(ownerId, persisted.OrganizerId);
		Assert.Equal(EventStatus.Draft, persisted.Status);
		Assert.Equal(initial.CreatedAt, persisted.CreatedAt);
		Assert.Equal("Hands-on lab", persisted.Description);
		var validState = EventFields(persisted);
		var invalid = ValidFields(category, await FormTokenAsync(browser, $"/Events/Edit/{id}"));
		invalid["Title"] = "Not Persisted";
		invalid["EndDateTime"] = "2026-05-08T08:00";
		var rejected = await SendFormAsync(browser, $"/Events/Edit/{id}", invalid);
		Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
		var html = await rejected.Content.ReadAsStringAsync();
		Assert.Contains("Not Persisted", html);
		Assert.Contains("End date and time must be after", html);
		Assert.Contains("Academic", html);
		Assert.Equal(validState, EventFields(await ReadEventAsync(database, id)));
		Assert.Equal(unrelatedBefore, EventFields(await ReadEventAsync(database, unrelated)));
	}

	// Lesson 5 exercise: an end time exactly equal to the start time is still invalid chronology.
	[Fact]
	public async Task Create_EndEqualsStart_RedisplaysChronologyErrorWithoutWrite()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, _) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var sentinel = await EventAsync(database, category, ownerId, "Boundary Sentinel Draft", EventStatus.Draft);
		var snapshot = EventFields(await ReadEventAsync(database, sentinel));
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);
		var fields = ValidFields(category, await FormTokenAsync(browser, "/Events/Create"));
		fields["EndDateTime"] = fields["StartDateTime"]; // Exact boundary: End == Start.
		var result = await SendFormAsync(browser, "/Events/Create", fields);
		Assert.Equal(HttpStatusCode.OK, result.StatusCode);
		var html = await result.Content.ReadAsStringAsync();
		Assert.Contains("End date and time must be after the start date and time.", html);
		Assert.Contains("Robotics Workshop", html); // Valid companion inputs retained.
		Assert.Contains("Engineering Hall", html);
		Assert.Contains("Academic", html); // Category options rebuilt.
		await using var db = database.CreateContext();
		Assert.Equal(1, await db.Events.CountAsync());
		Assert.Equal(snapshot, EventFields(await ReadEventAsync(database, sentinel)));
	}

	// Lesson 5 exercise: two Organizers with separate Drafts; route-ID and protected-field tampering.
	[Fact]
	public async Task Tampering_ForeignRouteAndProtectedFields_AreIgnored()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, otherId) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var ownDraft = await EventAsync(database, category, ownerId, "Owner Draft", EventStatus.Draft);
		var otherDraft = await EventAsync(database, category, otherId, "Other Organizer Draft", EventStatus.Draft);
		var ownBefore = EventFields(await ReadEventAsync(database, ownDraft));
		var otherBefore = EventFields(await ReadEventAsync(database, otherDraft));

		// Both accounts hold the Organizer role, so role membership alone does not grant the resource.
		using (var scope = host.Services.CreateScope())
		{
			var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
			Assert.True(await users.IsInRoleAsync((await users.FindByIdAsync(ownerId))!, RoleNames.Organizer));
			Assert.True(await users.IsInRoleAsync((await users.FindByIdAsync(otherId))!, RoleNames.Organizer));
		}

		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);

		// A valid-looking Edit built from the owner's own form, posted to the other Organizer's route ID.
		var edit = ValidFields(category, await FormTokenAsync(browser, $"/Events/Edit/{ownDraft}"));
		edit["Title"] = "Hijacked Title";
		edit["OrganizerId"] = ownerId;
		var hijack = await SendFormAsync(browser, $"/Events/Edit/{otherDraft}", edit);
		Assert.Equal(HttpStatusCode.NotFound, hijack.StatusCode);

		// Unexpected protected fields on Create are not bound.
		var create = ValidFields(category, await FormTokenAsync(browser, "/Events/Create"));
		create["Title"] = "Tamper Create";
		create["OrganizerId"] = otherId;
		create["Status"] = "Published";
		var created = await SendFormAsync(browser, "/Events/Create", create);
		Assert.Equal("/Events/Manage", Location(created).AbsolutePath);

		Assert.Equal(ownBefore, EventFields(await ReadEventAsync(database, ownDraft)));
		Assert.Equal(otherBefore, EventFields(await ReadEventAsync(database, otherDraft)));
		await using var db = database.CreateContext();
		var newEvent = await db.Events.AsNoTracking().SingleAsync(e => e.Title == "Tamper Create");
		Assert.Equal(ownerId, newEvent.OrganizerId);
		Assert.Equal(EventStatus.Draft, newEvent.Status);
		Assert.Equal(3, await db.Events.CountAsync());
	}

	private static async Task SetStartAsync(IsolatedSqlServerDatabase database, int id, DateTime start)
	{
		await using var db = database.CreateContext();
		var item = await db.Events.SingleAsync(e => e.Id == id);
		item.StartDateTime = start;
		item.EndDateTime = start.AddHours(2);
		await db.SaveChangesAsync();
	}

	private static async Task<HttpResponseMessage> CommandAsync(HttpClient browser, string path)
	{
		var token = await FormTokenAsync(browser, "/Events/Create");
		var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
		return await SendFormAsync(browser, path, fields);
	}

	[Fact]
	public async Task Publish_OwnedFutureDraft_UpdatesStateAndPublicDiscovery()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, _) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var id = await EventAsync(database, category, ownerId, "Future Robotics Forum", EventStatus.Draft);
		using var organizer = Browser(host);
		using var visitor = Browser(host);
		await SignInAsync(organizer, OwnerEmail);

		var query = $"/Events?search=Robotics&categoryId={category}&pageSize=25";
		var before = await visitor.GetAsync(query);
		Assert.Equal(HttpStatusCode.OK, before.StatusCode);
		Assert.DoesNotContain("Future Robotics Forum", await before.Content.ReadAsStringAsync());

		var publish = await CommandAsync(organizer, $"/Events/Publish/{id}");
		Assert.Equal("/Events/Manage", Location(publish).AbsolutePath);
		Assert.Equal(EventStatus.Published, (await ReadEventAsync(database, id)).Status);
		var published = await visitor.GetAsync(query);
		Assert.Equal(HttpStatusCode.OK, published.StatusCode);
		Assert.Contains("Future Robotics Forum", await published.Content.ReadAsStringAsync());

		var cancel = await CommandAsync(organizer, $"/Events/Cancel/{id}");
		Assert.Equal("/Events/Manage", Location(cancel).AbsolutePath);
		Assert.Equal(EventStatus.Cancelled, (await ReadEventAsync(database, id)).Status);
		var absent = await visitor.GetAsync(query);
		Assert.Equal(HttpStatusCode.OK, absent.StatusCode);
		Assert.DoesNotContain("Future Robotics Forum", await absent.Content.ReadAsStringAsync());
		var details = await visitor.GetAsync($"/Events/Details/{id}");
		Assert.Equal(HttpStatusCode.OK, details.StatusCode);
		Assert.Contains("This Event has been cancelled", await details.Content.ReadAsStringAsync());
	}

	[Theory]
	[InlineData("published")]
	[InlineData("cancelled")]
	[InlineData("at-start")]
	[InlineData("past-start")]
	public async Task Publish_RejectedStatesOrTimes_NeverWrite(string reason)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var clock = FixedClock();
		using var host = CreateHost(database, clock);
		var (ownerId, _) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var status = reason switch
		{
			"published" => EventStatus.Published,
			"cancelled" => EventStatus.Cancelled,
			_ => EventStatus.Draft
		};
		var id = await EventAsync(database, category, ownerId, "Guarded Event", status);
		var now = clock.GetLocalNow().DateTime;
		if (reason == "at-start") await SetStartAsync(database, id, now);
		if (reason == "past-start") await SetStartAsync(database, id, now.AddMinutes(-1));
		var snapshot = EventFields(await ReadEventAsync(database, id));
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);

		var response = await CommandAsync(browser, $"/Events/Publish/{id}");
		Assert.Equal("/Events/Manage", Location(response).AbsolutePath);
		Assert.Equal(snapshot, EventFields(await ReadEventAsync(database, id)));
		var feedback = await browser.GetAsync("/Events/Manage");
		Assert.Contains("error-message", await feedback.Content.ReadAsStringAsync());
	}

	[Theory]
	[InlineData("draft")]
	[InlineData("cancelled")]
	[InlineData("at-start")]
	[InlineData("past-start")]
	public async Task Cancel_RefusesIneligibleStateOrStart(string reason)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var clock = FixedClock();
		using var host = CreateHost(database, clock);
		var (ownerId, _) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var status = reason switch
		{
			"draft" => EventStatus.Draft,
			"cancelled" => EventStatus.Cancelled,
			_ => EventStatus.Published
		};
		var id = await EventAsync(database, category, ownerId, "Guarded Cancel", status);
		var now = clock.GetLocalNow().DateTime;
		if (reason == "at-start") await SetStartAsync(database, id, now);
		if (reason == "past-start") await SetStartAsync(database, id, now.AddMinutes(-1));
		var snapshot = EventFields(await ReadEventAsync(database, id));
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);

		Assert.Equal("/Events/Manage", Location(await CommandAsync(browser, $"/Events/Cancel/{id}")).AbsolutePath);
		Assert.Equal(snapshot, EventFields(await ReadEventAsync(database, id)));
		var feedback = await browser.GetAsync("/Events/Manage");
		Assert.Contains("error-message", await feedback.Content.ReadAsStringAsync());
	}

	[Fact]
	public async Task Delete_ConfirmationGetIsSafe_AndPostDeletesDraft()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, _) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var id = await EventAsync(database, category, ownerId, "Disposable Draft", EventStatus.Draft);
		var snapshot = EventFields(await ReadEventAsync(database, id));
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);

		var confirmation = await browser.GetAsync($"/Events/Delete/{id}");
		Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);
		Assert.Contains("Permanently Delete Draft", await confirmation.Content.ReadAsStringAsync());
		Assert.Equal(snapshot, EventFields(await ReadEventAsync(database, id)));
		var safeGet = await browser.GetAsync($"/Events/DeleteConfirmed/{id}");
		// With conventional MVC routing this host answers a GET to the POST-only action with 404; the Draft is untouched.
		Assert.Equal(HttpStatusCode.NotFound, safeGet.StatusCode);
		Assert.Equal(snapshot, EventFields(await ReadEventAsync(database, id)));

		Assert.Equal("/Events/Manage", Location(await CommandAsync(browser, $"/Events/DeleteConfirmed/{id}")).AbsolutePath);
		await using var verify = database.CreateContext();
		Assert.False(await verify.Events.AnyAsync(e => e.Id == id));
	}

	[Theory]
	[InlineData("published")]
	[InlineData("cancelled")]
	[InlineData("foreign")]
	public async Task Delete_RefusesPublishedCancelledAndForeign(string reason)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, otherId) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var id = await EventAsync(database, category, reason == "foreign" ? otherId : ownerId,
			"Retained Event", reason == "published" ? EventStatus.Published :
			reason == "cancelled" ? EventStatus.Cancelled : EventStatus.Draft);
		var snapshot = EventFields(await ReadEventAsync(database, id));
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);

		Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync($"/Events/Delete/{id}")).StatusCode);
		var response = await CommandAsync(browser, $"/Events/DeleteConfirmed/{id}");
		if (reason == "foreign") Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
		else Assert.Equal("/Events/Manage", Location(response).AbsolutePath);
		Assert.Equal(snapshot, EventFields(await ReadEventAsync(database, id)));
	}

	[Fact]
	public async Task Edit_Published_ValidAndInvalidChanges()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, otherId) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var id = await EventAsync(database, category, ownerId, "Original Published", EventStatus.Published);
		var created = (await ReadEventAsync(database, id)).CreatedAt;
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);
		var token = await FormTokenAsync(browser, $"/Events/Edit/{id}");
		var fields = ValidFields(category, token);
		fields["Title"] = "Revised Published Event";
		fields["OrganizerId"] = otherId;
		fields["Status"] = "Cancelled";
		fields["CreatedAt"] = "2000-01-01T00:00:00";

		Assert.Equal("/Events/Manage", Location(await SendFormAsync(browser, $"/Events/Edit/{id}", fields)).AbsolutePath);
		var saved = await ReadEventAsync(database, id);
		Assert.Equal("Revised Published Event", saved.Title);
		Assert.Equal("Hands-on lab", saved.Description);
		Assert.Equal(category, saved.CategoryId);
		Assert.Equal("Engineering Hall", saved.Location);
		Assert.Equal(new DateTime(2026, 5, 8, 10, 0, 0), saved.StartDateTime);
		Assert.Equal(new DateTime(2026, 5, 8, 12, 0, 0), saved.EndDateTime);
		Assert.Equal(40, saved.Capacity);
		Assert.Equal(ownerId, saved.OrganizerId);
		Assert.Equal(EventStatus.Published, saved.Status);
		Assert.Equal(created, saved.CreatedAt);

		fields["CategoryId"] = "999999";
		fields["Title"] = "Not Saved";
		var invalid = await SendFormAsync(browser, $"/Events/Edit/{id}", fields);
		Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
		var html = await invalid.Content.ReadAsStringAsync();
		Assert.Contains("Select an existing Category", html);
		Assert.Equal(EventFields(saved), EventFields(await ReadEventAsync(database, id)));
	}

	[Fact]
	public async Task Edit_CancelledIsRefused()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, _) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var id = await EventAsync(database, category, ownerId, "Frozen Cancelled", EventStatus.Cancelled);
		var snapshot = EventFields(await ReadEventAsync(database, id));
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);

		Assert.Equal("/Events/Manage", Location(await browser.GetAsync($"/Events/Edit/{id}")).AbsolutePath);
		var fields = ValidFields(category, await FormTokenAsync(browser, "/Events/Create"));
		Assert.Equal("/Events/Manage", Location(await SendFormAsync(browser, $"/Events/Edit/{id}", fields)).AbsolutePath);
		Assert.Equal(snapshot, EventFields(await ReadEventAsync(database, id)));
	}

	[Theory]
	[InlineData("Publish")]
	[InlineData("Cancel")]
	[InlineData("DeleteConfirmed")]
	[InlineData("Edit")]
	public async Task LifecyclePosts_RequireRoleAndAntiforgery(string action)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, _) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var id = await EventAsync(database, category, ownerId, "Protected Draft", EventStatus.Draft);
		var snapshot = EventFields(await ReadEventAsync(database, id));
		var path = $"/Events/{action}/{id}";

		using var anonymous = Browser(host);
		var anonymousResponse = await anonymous.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>()));
		Assert.Equal("/Account/Login", Location(anonymousResponse).AbsolutePath);

		using var participant = Browser(host);
		await SignInAsync(participant, ParticipantEmail);
		var participantToken = await FormTokenAsync(participant, "/Participant");
		var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = participantToken };
		var forbidden = await SendFormAsync(participant, path, fields);
		Assert.Equal("/Account/AccessDenied", Location(forbidden).AbsolutePath);

		using var organizer = Browser(host);
		await SignInAsync(organizer, OwnerEmail);
		var noToken = await organizer.PostAsync(path, new FormUrlEncodedContent(new Dictionary<string, string>()));
		Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
		Assert.Equal(snapshot, EventFields(await ReadEventAsync(database, id)));
	}

	[Theory]
	[InlineData("Publish")]
	[InlineData("Cancel")]
	public async Task Lifecycle_ForeignOwnerCannotMutate(string action)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (_, otherId) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var status = action == "Publish" ? EventStatus.Draft : EventStatus.Published;
		var id = await EventAsync(database, category, otherId, "Other Organizer Event", status);
		var snapshot = EventFields(await ReadEventAsync(database, id));
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);

		var result = await CommandAsync(browser, $"/Events/{action}/{id}");
		Assert.Equal(HttpStatusCode.NotFound, result.StatusCode);
		Assert.Equal(snapshot, EventFields(await ReadEventAsync(database, id)));
	}

	// Lesson 6 exercise: strict "start > now" boundary at -1 s, exactly now, and +1 s for both commands.
	[Theory]
	[InlineData("Publish", -1, false)]
	[InlineData("Publish", 0, false)]
	[InlineData("Publish", 1, true)]
	[InlineData("Cancel", -1, false)]
	[InlineData("Cancel", 0, false)]
	[InlineData("Cancel", 1, true)]
	public async Task Lifecycle_StartBoundary_IsStrictlyFuture(string action, int offsetSeconds, bool accepted)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var clock = FixedClock();
		using var host = CreateHost(database, clock);
		var (ownerId, _) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var origin = action == "Publish" ? EventStatus.Draft : EventStatus.Published;
		var id = await EventAsync(database, category, ownerId, "Boundary Event", origin);
		await SetStartAsync(database, id, clock.GetLocalNow().DateTime.AddSeconds(offsetSeconds));
		var before = await ReadEventAsync(database, id);
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);

		var response = await CommandAsync(browser, $"/Events/{action}/{id}");
		Assert.Equal("/Events/Manage", Location(response).AbsolutePath);
		var after = await ReadEventAsync(database, id);
		var expected = accepted
			? (action == "Publish" ? EventStatus.Published : EventStatus.Cancelled)
			: origin;
		Assert.Equal(expected, after.Status);
		Assert.Equal(before.StartDateTime, after.StartDateTime);
		Assert.Equal(before.Title, after.Title);
		var feedback = await (await browser.GetAsync("/Events/Manage")).Content.ReadAsStringAsync();
		Assert.Contains(accepted ? "status-message" : "error-message", feedback);
	}

	// Lesson 6 exercise: Organizer B swaps in Organizer A's eligible Event IDs on every lifecycle command.
	[Theory]
	[InlineData("Publish")]
	[InlineData("Cancel")]
	[InlineData("DeleteConfirmed")]
	[InlineData("Edit")]
	public async Task Lifecycle_ForgedOwnership_IsRefusedForEveryCommand(string action)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (organizerB, organizerA) = await AccountsAsync(host);
		var category = await CategoryAsync(database);
		var eligible = action == "Cancel" ? EventStatus.Published : EventStatus.Draft;
		var foreignId = await EventAsync(database, category, organizerA, "Organizer A Event", eligible);
		var ownId = await EventAsync(database, category, organizerB, "Organizer B Event", eligible);
		var foreignBefore = EventFields(await ReadEventAsync(database, foreignId));
		var ownBefore = EventFields(await ReadEventAsync(database, ownId));
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail); // Organizer B, holding a legitimate session and token.

		HttpResponseMessage response;
		if (action == "Edit")
		{
			var fields = ValidFields(category, await FormTokenAsync(browser, $"/Events/Edit/{ownId}"));
			fields["Title"] = "Forged Takeover";
			fields["OrganizerId"] = organizerB;
			fields["Status"] = "Published";
			response = await SendFormAsync(browser, $"/Events/Edit/{foreignId}", fields);
		}
		else
		{
			response = await CommandAsync(browser, $"/Events/{action}/{foreignId}");
		}

		Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
		Assert.Equal(foreignBefore, EventFields(await ReadEventAsync(database, foreignId)));
		Assert.Equal(ownBefore, EventFields(await ReadEventAsync(database, ownId)));
		await using var db = database.CreateContext();
		Assert.Equal(2, await db.Events.CountAsync());
	}

	private static async Task AssertFeedbackAsync(
		HttpResponseMessage response, string cssClass, string role, string expectedMessage)
	{
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		var html = await response.Content.ReadAsStringAsync();
		var pattern = $@"<p class=""{cssClass}"" role=""{role}"">(?<message>[\s\S]*?)</p>";
		var match = Regex.Match(html, pattern);
		Assert.True(match.Success, $"Expected a {role} message in the {cssClass} element.");
		Assert.Contains(expectedMessage, WebUtility.HtmlDecode(match.Groups["message"].Value));
	}

	[Fact]
	public async Task Register_ValidPost_PersistsAndConfirms()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, _) = await AccountsAsync(host);
		var categoryId = await CategoryAsync(database);
		var eventId = await EventAsync(database, categoryId, ownerId, "Successful Registration", EventStatus.Published);
		using var browser = Browser(host);
		await SignInAsync(browser, ParticipantEmail);
		var token = await FormTokenAsync(browser, $"/Events/Details/{eventId}");
		var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
		var post = await SendFormAsync(browser, $"/Registrations/Register/{eventId}", fields);
		Assert.Equal($"/Events/Details/{eventId}", Location(post).AbsolutePath);
		var details = await browser.GetAsync($"/Events/Details/{eventId}");
		Assert.Equal(HttpStatusCode.OK, details.StatusCode);
		var html = await details.Content.ReadAsStringAsync();
		await AssertFeedbackAsync(details, "status-message", "status", "Registration confirmed.");
		Assert.Matches(@"Current registrations</dt>\s*<dd>1</dd>", html);
		Assert.Matches(@"Remaining capacity</dt>\s*<dd>29</dd>", html);
		Assert.Contains("You already have a current Registration", html);
		await using var check = database.CreateContext();
		var participantId = await check.Users.Where(user => user.Email == ParticipantEmail)
			.Select(user => user.Id).SingleAsync();
		var registration = await check.Registrations
			.SingleAsync(row => row.UserId == participantId && row.EventId == eventId);
		Assert.Equal(FixedClock().GetLocalNow().DateTime, registration.CreatedAt);
		Assert.Equal(1, await check.Registrations.CountAsync(row => row.EventId == eventId));
	}

	[Fact]
	public async Task Register_DraftPost_ExplainsUnavailability()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, _) = await AccountsAsync(host);
		var categoryId = await CategoryAsync(database);
		var publishedId = await EventAsync(database, categoryId, ownerId, "Token Source", EventStatus.Published);
		var draftId = await EventAsync(database, categoryId, ownerId, "Private Draft", EventStatus.Draft);
		using var browser = Browser(host);
		await SignInAsync(browser, ParticipantEmail);
		var token = await FormTokenAsync(browser, $"/Events/Details/{publishedId}");
		var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
		var post = await SendFormAsync(browser, $"/Registrations/Register/{draftId}", fields);
		Assert.Equal("/Events", Location(post).AbsolutePath);
		var catalog = await browser.GetAsync(Location(post).PathAndQuery);
		await AssertFeedbackAsync(catalog, "error-message", "alert", "Registration is unavailable for this Event.");
		var draftDetails = await browser.GetAsync($"/Events/Details/{draftId}");
		Assert.Equal(HttpStatusCode.NotFound, draftDetails.StatusCode);
		await using var check = database.CreateContext();
		Assert.Equal(0, await check.Registrations.CountAsync(row => row.EventId == draftId));
	}

	[Fact]
	public async Task Register_RequiresAuthenticationAndAntiforgery()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, _) = await AccountsAsync(host);
		var categoryId = await CategoryAsync(database);
		var eventId = await EventAsync(database, categoryId, ownerId, "Protected Registration", EventStatus.Published);
		using var anonymous = Browser(host);
		var anonymousPost = await anonymous.PostAsync($"/Registrations/Register/{eventId}",
			new FormUrlEncodedContent(new Dictionary<string, string>()));
		Assert.Equal("/Account/Login", Location(anonymousPost).AbsolutePath);
		using var participant = Browser(host);
		await SignInAsync(participant, ParticipantEmail);
		var noToken = await participant.PostAsync($"/Registrations/Register/{eventId}",
			new FormUrlEncodedContent(new Dictionary<string, string>()));
		Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
		await using var check = database.CreateContext();
		Assert.Equal(0, await check.Registrations.CountAsync(r => r.EventId == eventId));
	}

	[Fact]
	public async Task OwnCancellation_DoesNotDeleteAnotherUsersRegistration()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, otherId) = await AccountsAsync(host);
		var categoryId = await CategoryAsync(database);
		var eventId = await EventAsync(database, categoryId, ownerId, "Cancellation Scope", EventStatus.Published);
		int ownId;
		int foreignId;
		await using (var setup = database.CreateContext())
		{
			var participantId = await setup.Users.Where(u => u.Email == ParticipantEmail).Select(u => u.Id).SingleAsync();
			var own = new Registration { UserId = participantId, EventId = eventId,
				CreatedAt = FixedClock().GetLocalNow().DateTime };
			var foreign = new Registration { UserId = otherId, EventId = eventId,
				CreatedAt = FixedClock().GetLocalNow().DateTime };
			setup.Registrations.AddRange(own, foreign);
			await setup.SaveChangesAsync();
			ownId = own.Id;
			foreignId = foreign.Id;
		}
		using var browser = Browser(host);
		await SignInAsync(browser, ParticipantEmail);
		var token = await FormTokenAsync(browser, "/Registrations/Mine");
		var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
		var foreignPost = await SendFormAsync(browser, $"/Registrations/Cancel/{foreignId}", fields);
		Assert.Equal(HttpStatusCode.NotFound, foreignPost.StatusCode);
		await using (var check = database.CreateContext())
			Assert.Equal(2, await check.Registrations.CountAsync(r => r.EventId == eventId));
		var ownPost = await SendFormAsync(browser, $"/Registrations/Cancel/{ownId}", fields);
		Assert.Equal("/Registrations/Mine", Location(ownPost).AbsolutePath);
		var mine = await browser.GetAsync("/Registrations/Mine");
		await AssertFeedbackAsync(mine, "status-message", "status",
			"Your Registration was cancelled and the place is available again.");
		await using var verify = database.CreateContext();
		Assert.Equal(1, await verify.Registrations.CountAsync(r => r.EventId == eventId));
		Assert.True(await verify.Registrations.AnyAsync(r => r.Id == foreignId));
	}

	[Fact]
	public async Task PublishedCapacity_BelowCurrentCount_IsRejected()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, otherId) = await AccountsAsync(host);
		var categoryId = await CategoryAsync(database);
		var eventId = await EventAsync(database, categoryId, ownerId, "Capacity Floor", EventStatus.Published);
		await using (var setup = database.CreateContext())
		{
			var participantId = await setup.Users.Where(u => u.Email == ParticipantEmail).Select(u => u.Id).SingleAsync();
			setup.Registrations.AddRange(new Registration
				{
					UserId = participantId, EventId = eventId, CreatedAt = FixedClock().GetLocalNow().DateTime
				},
				new Registration { UserId = otherId, EventId = eventId, CreatedAt = FixedClock().GetLocalNow().DateTime });
			await setup.SaveChangesAsync();
		}
		var before = EventFields(await ReadEventAsync(database, eventId));
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);
		var fields = ValidFields(categoryId, await FormTokenAsync(browser, $"/Events/Edit/{eventId}"));
		fields["Capacity"] = "1";
		var response = await SendFormAsync(browser, $"/Events/Edit/{eventId}", fields);
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		Assert.Contains("Capacity cannot be lower", await response.Content.ReadAsStringAsync());
		Assert.Equal(before, EventFields(await ReadEventAsync(database, eventId)));
	}

	[Fact]
	public async Task DraftDelete_WithRegistration_IsRefused()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, _) = await AccountsAsync(host);
		var categoryId = await CategoryAsync(database);
		var eventId = await EventAsync(database, categoryId, ownerId, "Protected Draft", EventStatus.Draft);
		await using (var setup = database.CreateContext())
		{
			var participantId = await setup.Users.Where(u => u.Email == ParticipantEmail).Select(u => u.Id).SingleAsync();
			setup.Registrations.Add(new Registration { UserId = participantId, EventId = eventId,
				CreatedAt = FixedClock().GetLocalNow().DateTime });
			await setup.SaveChangesAsync();
		}
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);
		var response = await CommandAsync(browser, $"/Events/DeleteConfirmed/{eventId}");
		Assert.Equal("/Events/Manage", Location(response).AbsolutePath);
		var manage = await browser.GetAsync("/Events/Manage");
		await AssertFeedbackAsync(manage, "error-message", "alert",
			"This Draft Event cannot be deleted while current Registrations exist.");
		await using var check = database.CreateContext();
		Assert.True(await check.Events.AnyAsync(e => e.Id == eventId));
		Assert.True(await check.Registrations.AnyAsync(r => r.EventId == eventId));
	}

	private static async Task<int> PrepareCapacityCompetitionAsync(
		IsolatedSqlServerDatabase database, int categoryId, string ownerId, string existingUserId)
	{
		var eventId = await EventAsync(database, categoryId, ownerId, "Capacity Coordination", EventStatus.Published);
		await using var db = database.CreateContext();
		var eventItem = await db.Events.SingleAsync(item => item.Id == eventId);
		eventItem.Capacity = 2;
		db.Registrations.Add(new Registration
		{
			UserId = existingUserId, EventId = eventId, CreatedAt = FixedClock().GetLocalNow().DateTime
		});
		await db.SaveChangesAsync();
		return eventId;
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task RegisterAndCapacityEdit_OrderedWritesPreserveInvariant(bool registerFirst)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, existingUserId) = await AccountsAsync(host);
		var categoryId = await CategoryAsync(database);
		var eventId = await PrepareCapacityCompetitionAsync(database, categoryId, ownerId, existingUserId);
		using var organizer = Browser(host);
		using var participant = Browser(host);
		await SignInAsync(organizer, OwnerEmail);
		await SignInAsync(participant, ParticipantEmail);
		var edit = ValidFields(categoryId, await FormTokenAsync(organizer, $"/Events/Edit/{eventId}"));
		edit["Capacity"] = "1";
		var token = await FormTokenAsync(participant, $"/Events/Details/{eventId}");
		var register = new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
		if (registerFirst)
		{
			var registrationResponse = await SendFormAsync(participant, $"/Registrations/Register/{eventId}", register);
			Assert.Equal($"/Events/Details/{eventId}", Location(registrationResponse).AbsolutePath);
			var registrationDetails = await participant.GetAsync($"/Events/Details/{eventId}");
			await AssertFeedbackAsync(registrationDetails, "status-message", "status", "Registration confirmed.");
			var editResponse = await SendFormAsync(organizer, $"/Events/Edit/{eventId}", edit);
			Assert.Equal(HttpStatusCode.OK, editResponse.StatusCode);
			Assert.Contains("Capacity cannot be lower", await editResponse.Content.ReadAsStringAsync());
		}
		else
		{
			var editResponse = await SendFormAsync(organizer, $"/Events/Edit/{eventId}", edit);
			Assert.Equal("/Events/Manage", Location(editResponse).AbsolutePath);
			var registrationResponse = await SendFormAsync(participant, $"/Registrations/Register/{eventId}", register);
			Assert.Equal($"/Events/Details/{eventId}", Location(registrationResponse).AbsolutePath);
			var registrationDetails = await participant.GetAsync($"/Events/Details/{eventId}");
			await AssertFeedbackAsync(registrationDetails, "error-message", "alert", "No places are currently available.");
		}
		await using var check = database.CreateContext();
		var count = await check.Registrations.CountAsync(row => row.EventId == eventId);
		var capacity = await check.Events.Where(item => item.Id == eventId).Select(item => item.Capacity).SingleAsync();
		Assert.Equal(registerFirst ? 2 : 1, count);
		Assert.Equal(registerFirst ? 2 : 1, capacity);
	}

	[Fact]
	public async Task RegisterAndCapacityEdit_CompetingPostsPreserveInvariant()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, existingUserId) = await AccountsAsync(host);
		var categoryId = await CategoryAsync(database);
		var eventId = await PrepareCapacityCompetitionAsync(database, categoryId, ownerId, existingUserId);
		using var organizer = Browser(host);
		using var participant = Browser(host);
		await SignInAsync(organizer, OwnerEmail);
		await SignInAsync(participant, ParticipantEmail);
		var edit = ValidFields(categoryId, await FormTokenAsync(organizer, $"/Events/Edit/{eventId}"));
		edit["Capacity"] = "1";
		var token = await FormTokenAsync(participant, $"/Events/Details/{eventId}");
		var register = new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
		var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		async Task<HttpResponseMessage> SubmitAsync(HttpClient browser, string route, Dictionary<string, string> fields)
		{
			await gate.Task;
			return await SendFormAsync(browser, route, fields);
		}
		var registrationTask = SubmitAsync(participant, $"/Registrations/Register/{eventId}", register);
		var editTask = SubmitAsync(organizer, $"/Events/Edit/{eventId}", edit);
		gate.SetResult(true);
		var responses = await Task.WhenAll(registrationTask, editTask);
		Assert.Equal($"/Events/Details/{eventId}", Location(responses[0]).AbsolutePath);
		await using var check = database.CreateContext();
		var count = await check.Registrations.CountAsync(row => row.EventId == eventId);
		var capacity = await check.Events.Where(item => item.Id == eventId).Select(item => item.Capacity).SingleAsync();
		Assert.True(count <= capacity);
		var registrationDetails = await participant.GetAsync($"/Events/Details/{eventId}");
		if (count == 2 && capacity == 2)
		{
			Assert.Equal(HttpStatusCode.OK, responses[1].StatusCode);
			Assert.Contains("Capacity cannot be lower", await responses[1].Content.ReadAsStringAsync());
			await AssertFeedbackAsync(registrationDetails, "status-message", "status", "Registration confirmed.");
		}
		else
		{
			Assert.Equal(1, count);
			Assert.Equal(1, capacity);
			Assert.Equal("/Events/Manage", Location(responses[1]).AbsolutePath);
			await AssertFeedbackAsync(registrationDetails, "error-message", "alert", "No places are currently available.");
		}
	}

	// Lesson 7 exercise: cancelling an owned Registration exactly at the scheduled start is refused.
	[Fact]
	public async Task Cancel_AtExactStart_IsRefusedAndRowRemains()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var clock = FixedClock();
		using var host = CreateHost(database, clock);
		var (ownerId, _) = await AccountsAsync(host);
		var categoryId = await CategoryAsync(database);
		var eventId = await EventAsync(database, categoryId, ownerId, "Starting Now", EventStatus.Published);
		int registrationId;
		await using (var setup = database.CreateContext())
		{
			var participantId = await setup.Users.Where(u => u.Email == ParticipantEmail).Select(u => u.Id).SingleAsync();
			var row = new Registration { UserId = participantId, EventId = eventId,
				CreatedAt = clock.GetLocalNow().DateTime.AddDays(-1) };
			setup.Registrations.Add(row);
			await setup.SaveChangesAsync();
			registrationId = row.Id;
		}
		await SetStartAsync(database, eventId, clock.GetLocalNow().DateTime);
		using var browser = Browser(host);
		await SignInAsync(browser, ParticipantEmail);
		var token = await FormTokenAsync(browser, "/Registrations/Mine");
		var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
		var response = await SendFormAsync(browser, $"/Registrations/Cancel/{registrationId}", fields);
		Assert.Equal("/Registrations/Mine", Location(response).AbsolutePath);
		var mine = await browser.GetAsync("/Registrations/Mine");
		await AssertFeedbackAsync(mine, "error-message", "alert",
			"A Registration can be cancelled only before the Event begins.");
		await using var verify = database.CreateContext();
		Assert.True(await verify.Registrations.AnyAsync(r => r.Id == registrationId));
	}

	private static async Task GrantAdministratorAsync(WebApplicationFactory<Program> host, string email)
	{
		using var scope = host.Services.CreateScope();
		var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
		var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
		var adminRole = await roles.FindByNameAsync(RoleNames.Administrator);

		if (adminRole is null)
		{
			var created = await roles.CreateAsync(new IdentityRole(RoleNames.Administrator));
			Assert.True(created.Succeeded);
		}

		var user = await users.FindByEmailAsync(email);
		Assert.NotNull(user);
		var assigned = await users.AddToRoleAsync(user!, RoleNames.Administrator);
		Assert.True(assigned.Succeeded);
	}

	[Fact]
	public async Task OrganizerOversight_OwnerForeignAndDualRoleScopesAreEnforced()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, otherId) = await AccountsAsync(host);
		var categoryId = await CategoryAsync(database);
		var ownedId = await EventAsync(database, categoryId, ownerId, "Owned Oversight", EventStatus.Published);
		var foreignId = await EventAsync(database, categoryId, otherId, "Foreign Oversight", EventStatus.Published);

		await using (var arrange = database.CreateContext())
		{
			var participantId = await arrange.Users.Where(user => user.Email == ParticipantEmail)
				.Select(user => user.Id).SingleAsync();
			arrange.Registrations.Add(new Registration
			{
				UserId = participantId, EventId = foreignId, CreatedAt = FixedClock().GetLocalNow().DateTime
			});
			await arrange.SaveChangesAsync();
		}

		using var owner = Browser(host);
		await SignInAsync(owner, OwnerEmail);
		var owned = await owner.GetAsync($"/Events/Registrations/{ownedId}");
		Assert.Equal(HttpStatusCode.OK, owned.StatusCode);

		var foreign = await owner.GetAsync($"/Events/Registrations/{foreignId}");
		Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
		Assert.DoesNotContain(ParticipantEmail, await foreign.Content.ReadAsStringAsync());

		using var participant = Browser(host);
		await SignInAsync(participant, ParticipantEmail);
		var denied = await participant.GetAsync($"/Events/Registrations/{foreignId}");
		Assert.Equal("/Account/AccessDenied", Location(denied).AbsolutePath);

		await GrantAdministratorAsync(host, OwnerEmail);
		using var dualRole = Browser(host);
		await SignInAsync(dualRole, OwnerEmail);
		var allowed = await dualRole.GetAsync($"/Events/Registrations/{foreignId}");
		Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
		var html = await allowed.Content.ReadAsStringAsync();
		Assert.Contains(ParticipantEmail, html);
		Assert.Contains("Current registrations", html);
	}

	[Theory]
	[InlineData("/Admin")]
	[InlineData("/Admin/Events")]
	[InlineData("/AdminUsers")]
	[InlineData("/AdminCategories")]
	public async Task AdminRoutes_RequireAdministrator(string path)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		await AccountsAsync(host);
		using var participant = Browser(host);
		await SignInAsync(participant, ParticipantEmail);

		var response = await participant.GetAsync(path);
		Assert.Equal("/Account/AccessDenied", Location(response).AbsolutePath);
	}

	[Fact]
	public async Task AdminCancel_FuturePublishedOtherOwnersEvent_RetainsOrganizerId()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, otherId) = await AccountsAsync(host);
		await GrantAdministratorAsync(host, OwnerEmail);
		var categoryId = await CategoryAsync(database);
		var eventId = await EventAsync(database, categoryId, otherId, "Other Owner Published", EventStatus.Published);

		using var admin = Browser(host);
		await SignInAsync(admin, OwnerEmail);
		var token = await FormTokenAsync(admin, "/Admin/Events");
		var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
		var post = await SendFormAsync(admin, $"/Admin/CancelEvent/{eventId}", fields);
		Assert.Equal("/Admin/Events", Location(post).AbsolutePath);

		await using var verify = database.CreateContext();
		var eventItem = await verify.Events.AsNoTracking().SingleAsync(item => item.Id == eventId);
		Assert.Equal(EventStatus.Cancelled, eventItem.Status);
		Assert.Equal(otherId, eventItem.OrganizerId);
	}

	[Fact]
	public async Task AdminCancel_MissingAntiforgeryTokenIsRejected()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (_, otherId) = await AccountsAsync(host);
		await GrantAdministratorAsync(host, OwnerEmail);
		var categoryId = await CategoryAsync(database);
		var eventId = await EventAsync(database, categoryId, otherId, "Token Protected", EventStatus.Published);

		using var admin = Browser(host);
		await SignInAsync(admin, OwnerEmail);
		var fields = new Dictionary<string, string>();
		var refused = await SendFormAsync(admin, $"/Admin/CancelEvent/{eventId}", fields);
		Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

		var saved = await ReadEventAsync(database, eventId);
		Assert.Equal(EventStatus.Published, saved.Status);
		Assert.Equal(otherId, saved.OrganizerId);
	}

	[Theory]
	[InlineData("draft")]
	[InlineData("cancelled")]
	[InlineData("at-start")]
	[InlineData("past-start")]
	public async Task AdminCancel_RejectsInvalidStateAndTime(string kind)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var clock = FixedClock();
		using var host = CreateHost(database, clock);
		var (_, otherId) = await AccountsAsync(host);
		await GrantAdministratorAsync(host, OwnerEmail);
		var categoryId = await CategoryAsync(database);
		var status = kind == "draft" ? EventStatus.Draft : kind == "cancelled" ? EventStatus.Cancelled : EventStatus.Published;
		var id = await EventAsync(database, categoryId, otherId, "Ineligible Admin Cancellation", status);
		var sourceId = await EventAsync(database, categoryId, otherId, "Eligible Token Source", EventStatus.Published);
		if (kind is "at-start" or "past-start")
		{
			var start = clock.GetLocalNow().DateTime;
			await SetStartAsync(database, id, kind == "at-start" ? start : start.AddMinutes(-1));
		}

		using var admin = Browser(host);
		await SignInAsync(admin, OwnerEmail);
		var token = await FormTokenAsync(admin, "/Admin/Events");
		var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
		var response = await SendFormAsync(admin, $"/Admin/CancelEvent/{id}", fields);
		Assert.Equal("/Admin/Events", Location(response).AbsolutePath);

		var saved = await ReadEventAsync(database, id);
		Assert.Equal(status, saved.Status);
		Assert.Equal(otherId, saved.OrganizerId);
		Assert.Equal(EventStatus.Published, (await ReadEventAsync(database, sourceId)).Status);
		var followUp = await admin.GetAsync("/Admin/Events");
		var expectedRefusal = kind is "draft" or "cancelled" ? "Only a Published Event can be cancelled."
			: "A Published Event can be cancelled only before it starts.";
		var feedback = await followUp.Content.ReadAsStringAsync();
		Assert.Contains("role=\"alert\"", feedback);
		Assert.Contains(expectedRefusal, feedback);
	}

	[Fact]
	public async Task OrganizerRole_GrantAndRemoveChangeMembershipOnly()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		await AccountsAsync(host);
		await GrantAdministratorAsync(host, OwnerEmail);
		var categoryId = await CategoryAsync(database);

		string participantId;
		string originalDisplayName;
		using (var scope = host.Services.CreateScope())
		{
			var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
			var target = await users.FindByEmailAsync(ParticipantEmail);
			Assert.NotNull(target);
			participantId = target!.Id;
			originalDisplayName = target.DisplayName;
			Assert.False(await users.IsInRoleAsync(target, RoleNames.Administrator));
		}

		using var admin = Browser(host);
		await SignInAsync(admin, OwnerEmail);
		var token = await FormTokenAsync(admin, "/AdminUsers");
		var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
		var grant = await SendFormAsync(admin, $"/AdminUsers/GrantOrganizer/{participantId}", fields);
		Assert.Equal("/AdminUsers", Location(grant).AbsolutePath);
		var ownedId = await EventAsync(database, categoryId, participantId, "Stable Ownership", EventStatus.Draft);

		using var promoted = Browser(host);
		await SignInAsync(promoted, ParticipantEmail);
		Assert.Equal(HttpStatusCode.OK, (await promoted.GetAsync("/Events/Manage")).StatusCode);

		var remove = await SendFormAsync(admin, $"/AdminUsers/RemoveOrganizer/{participantId}", fields);
		Assert.Equal("/AdminUsers", Location(remove).AbsolutePath);
		using var demoted = Browser(host);
		await SignInAsync(demoted, ParticipantEmail);
		Assert.Equal("/Account/AccessDenied", Location(await demoted.GetAsync("/Events/Manage")).AbsolutePath);

		using var verification = host.Services.CreateScope();
		var manager = verification.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
		var participant = await manager.FindByIdAsync(participantId);
		Assert.NotNull(participant);
		Assert.False(await manager.IsInRoleAsync(participant!, RoleNames.Organizer));
		Assert.False(await manager.IsInRoleAsync(participant!, RoleNames.Administrator));
		Assert.Equal(originalDisplayName, participant!.DisplayName);
		Assert.Equal(ParticipantEmail, participant.Email);
		var actingAdmin = await manager.FindByEmailAsync(OwnerEmail);
		Assert.NotNull(actingAdmin);
		Assert.True(await manager.IsInRoleAsync(actingAdmin!, RoleNames.Administrator));
		Assert.Equal(participantId, (await ReadEventAsync(database, ownedId)).OrganizerId);
	}

	[Fact]
	public async Task Categories_CaseVariantNamesConflict()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		await AccountsAsync(host);
		await GrantAdministratorAsync(host, OwnerEmail);
		var academicId = await CategoryAsync(database);

		using var admin = Browser(host);
		await SignInAsync(admin, OwnerEmail);
		var token = await FormTokenAsync(admin, "/AdminCategories/Create");
		var fields = new Dictionary<string, string>
		{
			["Name"] = "Music",
			["__RequestVerificationToken"] = token
		};
		var created = await SendFormAsync(admin, "/AdminCategories/Create", fields);
		Assert.Equal("/AdminCategories", Location(created).AbsolutePath);

		fields["Name"] = "music";
		var duplicate = await SendFormAsync(admin, "/AdminCategories/Create", fields);
		Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode);
		Assert.Contains("already exists", await duplicate.Content.ReadAsStringAsync());

		fields["Name"] = "MUSIC";
		var editConflict = await SendFormAsync(admin, $"/AdminCategories/Edit/{academicId}", fields);
		Assert.Equal(HttpStatusCode.OK, editConflict.StatusCode);
		Assert.Contains("already exists", await editConflict.Content.ReadAsStringAsync());

		fields["Name"] = "Academic";
		var sameName = await SendFormAsync(admin, $"/AdminCategories/Edit/{academicId}", fields);
		Assert.Equal("/AdminCategories", Location(sameName).AbsolutePath);
		await using var verify = database.CreateContext();
		var names = await verify.Categories.AsNoTracking().Select(category => category.Name).ToListAsync();
		Assert.Equal(1, names.Count(name => name.Equals("Music", StringComparison.OrdinalIgnoreCase)));
		Assert.Contains("Academic", names);
	}

	[Fact]
	public async Task CategoryDatabase_UniqueIndexRejectsCaseVariants()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		await using var db = database.CreateContext();
		db.Categories.Add(new Category { Name = "Design" });
		await db.SaveChangesAsync();

		db.Categories.Add(new Category { Name = "design" });
		var exception = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
		var sqlError = Assert.IsType<Microsoft.Data.SqlClient.SqlException>(exception.InnerException);
		Assert.True(sqlError.Number is 2601 or 2627);
		Assert.Contains("IX_Categories_Name", sqlError.Message, StringComparison.OrdinalIgnoreCase);

		await using var verification = database.CreateContext();
		var saved = await verification.Categories.AsNoTracking().Where(category => category.Name == "Design")
			.Select(category => category.Name).ToListAsync();
		Assert.Single(saved);
		Assert.Equal("Design", saved[0]);
	}

	[Fact]
	public async Task CategoryDelete_ReferencedRefusedAndUnusedSucceeds()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, _) = await AccountsAsync(host);
		await GrantAdministratorAsync(host, OwnerEmail);
		var referencedId = await CategoryAsync(database);
		var eventId = await EventAsync(database, referencedId, ownerId, "Keep Event", EventStatus.Draft);
		int unusedId;
		await using (var arrange = database.CreateContext())
		{
			var unused = new Category { Name = "Unused Seminar" };
			arrange.Categories.Add(unused);
			await arrange.SaveChangesAsync();
			unusedId = unused.Id;
		}

		using var admin = Browser(host);
		await SignInAsync(admin, OwnerEmail);
		var token = await FormTokenAsync(admin, "/AdminCategories/Create");
		var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
		var refused = await SendFormAsync(admin, $"/AdminCategories/DeleteConfirmed/{referencedId}", fields);
		Assert.Equal("/AdminCategories", Location(refused).AbsolutePath);
		var feedbackResponse = await admin.GetAsync("/AdminCategories");
		Assert.Equal(HttpStatusCode.OK, feedbackResponse.StatusCode);
		var feedbackHtml = await feedbackResponse.Content.ReadAsStringAsync();
		Assert.Contains("This Category is in use and cannot be deleted.", feedbackHtml);

		await using (var verify = database.CreateContext())
		{
			Assert.True(await verify.Categories.AnyAsync(category => category.Id == referencedId));
			Assert.True(await verify.Events.AnyAsync(item => item.Id == eventId && item.CategoryId == referencedId));
		}

		var deleted = await SendFormAsync(admin, $"/AdminCategories/DeleteConfirmed/{unusedId}", fields);
		Assert.Equal("/AdminCategories", Location(deleted).AbsolutePath);
		await using var final = database.CreateContext();
		Assert.False(await final.Categories.AnyAsync(category => category.Id == unusedId));
	}

	// ---- Lesson 8 rendered-HTML regressions named in the guide's test inventory. The guide states their
	// ---- contract but does not print their source, so they are authored here with the existing helpers.

	private sealed record BulkRow(int Id, string Title, EventStatus Status, string OrganizerId);

	private static async Task<List<BulkRow>> BulkEventsAsync(
		IsolatedSqlServerDatabase database, int categoryId, IReadOnlyList<string> ownerIds, int count)
	{
		await using var db = database.CreateContext();
		var start = new DateTime(2026, 5, 1, 10, 0, 0); // Identical starts: order falls back to Event Id.
		var statuses = new[] { EventStatus.Draft, EventStatus.Published, EventStatus.Cancelled };
		for (var number = 1; number <= count; number++)
		{
			db.Events.Add(new Event
			{
				Title = $"Bulk Event {number:00}", Description = "Administrator paging fixture",
				Location = "Paging Hall", CategoryId = categoryId,
				StartDateTime = start, EndDateTime = start.AddHours(2), Capacity = 20,
				CreatedAt = new DateTime(2026, 4, 1, 9, 0, 0),
				OrganizerId = ownerIds[number % ownerIds.Count], Status = statuses[number % statuses.Length]
			});
		}
		await db.SaveChangesAsync();
		return await db.Events.AsNoTracking()
			.OrderBy(e => e.StartDateTime).ThenBy(e => e.Id)
			.Select(e => new BulkRow(e.Id, e.Title, e.Status, e.OrganizerId))
			.ToListAsync();
	}

	private static List<string> CardTitles(string html) =>
		Regex.Matches(html, @"<h2>(Bulk Event \d{2})</h2>").Select(match => match.Groups[1].Value).ToList();

	[Fact]
	public async Task RegistrationLinks_ReflectIndependentRolesAndOwnerScope()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, otherId) = await AccountsAsync(host);
		var categoryId = await CategoryAsync(database);
		var owned = new[]
		{
			await EventAsync(database, categoryId, ownerId, "Owned Draft Link", EventStatus.Draft),
			await EventAsync(database, categoryId, ownerId, "Owned Published Link", EventStatus.Published),
			await EventAsync(database, categoryId, ownerId, "Owned Cancelled Link", EventStatus.Cancelled)
		};
		var foreignId = await EventAsync(database, categoryId, otherId, "Foreign Published Link", EventStatus.Published);

		// Organizer-only: every owned status has the link; the foreign Event has neither link nor access.
		using var organizer = Browser(host);
		await SignInAsync(organizer, OwnerEmail);
		var manage = await (await organizer.GetAsync("/Events/Manage")).Content.ReadAsStringAsync();
		foreach (var id in owned)
		{
			Assert.Contains($"href=\"/Events/Registrations/{id}\"", manage);
			Assert.Equal(HttpStatusCode.OK, (await organizer.GetAsync($"/Events/Registrations/{id}")).StatusCode);
		}
		Assert.DoesNotContain($"/Events/Registrations/{foreignId}", manage);
		Assert.Equal(HttpStatusCode.NotFound, (await organizer.GetAsync($"/Events/Registrations/{foreignId}")).StatusCode);

		// Administrator-only: oversight lists every Event but offers no Organizer-only Registrations link.
		await GrantAdministratorAsync(host, ParticipantEmail);
		using var adminOnly = Browser(host);
		await SignInAsync(adminOnly, ParticipantEmail);
		var adminResponse = await adminOnly.GetAsync("/Admin/Events");
		Assert.Equal(HttpStatusCode.OK, adminResponse.StatusCode);
		var adminHtml = await adminResponse.Content.ReadAsStringAsync();
		Assert.Contains("Foreign Published Link", adminHtml);
		Assert.Contains("Owned Draft Link", adminHtml);
		Assert.DoesNotContain("/Events/Registrations/", adminHtml);
		Assert.Equal("/Account/AccessDenied",
			Location(await adminOnly.GetAsync($"/Events/Registrations/{foreignId}")).AbsolutePath);

		// Organizer + Administrator: every card links to Registrations and every destination is allowed.
		await GrantAdministratorAsync(host, OtherEmail);
		using var dualRole = Browser(host);
		await SignInAsync(dualRole, OtherEmail);
		var dualHtml = await (await dualRole.GetAsync("/Admin/Events")).Content.ReadAsStringAsync();
		foreach (var id in owned.Append(foreignId))
		{
			Assert.Contains($"href=\"/Events/Registrations/{id}\"", dualHtml);
			Assert.Equal(HttpStatusCode.OK, (await dualRole.GetAsync($"/Events/Registrations/{id}")).StatusCode);
		}
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(10)]
	[InlineData(11)]
	public async Task AdminEvents_EmptyAndFirstPageBoundaries_AreExplicit(int count)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, otherId) = await AccountsAsync(host);
		await GrantAdministratorAsync(host, OwnerEmail);
		var categoryId = await CategoryAsync(database);
		var rows = await BulkEventsAsync(database, categoryId, new[] { ownerId, otherId }, count);
		using var admin = Browser(host);
		await SignInAsync(admin, OwnerEmail);

		var response = await admin.GetAsync("/Admin/Events");
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		var html = await response.Content.ReadAsStringAsync();
		Assert.Equal(rows.Take(10).Select(row => row.Title), CardTitles(html));

		if (count == 0)
		{
			Assert.Contains("No Events have been created.", html);
			Assert.DoesNotContain("event-page-status", html);
			Assert.DoesNotContain("event-pagination", html);
			return;
		}

		Assert.Contains($"Showing 1–{Math.Min(count, 10)} of {count} Events.", html);
		Assert.Contains($"Page 1 of {(count + 9) / 10}", html);
		if (count <= 10)
		{
			Assert.DoesNotContain("event-pagination", html);
			Assert.DoesNotContain("rel=\"next\"", html);
			return;
		}

		Assert.Contains("rel=\"next\"", html);
		Assert.Contains("/Admin/Events?page=2&amp;pageSize=10", html);
		var second = await (await admin.GetAsync("/Admin/Events?page=2&pageSize=10")).Content.ReadAsStringAsync();
		Assert.Contains("Showing 11–11 of 11 Events.", second);
		Assert.Equal(rows.Skip(10).Select(row => row.Title), CardTitles(second));
		Assert.DoesNotContain("rel=\"next\"", second);
	}

	[Fact]
	public async Task AdminEvents_PaginatesAcrossAllOwnersAndStatuses_WithStablePageState()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, otherId) = await AccountsAsync(host);
		await GrantAdministratorAsync(host, OwnerEmail);
		var categoryId = await CategoryAsync(database);
		var rows = await BulkEventsAsync(database, categoryId, new[] { ownerId, otherId }, 57);
		using var admin = Browser(host);
		await SignInAsync(admin, OwnerEmail);

		foreach (var size in new[] { 10, 25, 50 })
		{
			var html = await (await admin.GetAsync($"/Admin/Events?pageSize={size}")).Content.ReadAsStringAsync();
			Assert.Equal(rows.Take(size).Select(row => row.Title), CardTitles(html));
			Assert.Contains($"Showing 1–{size} of 57 Events.", html);
			Assert.Contains($"Page 1 of {(57 + size - 1) / size}", html);
			Assert.Contains($"<option value=\"{size}\" selected", html);
			if (size == 50)
			{
				Assert.Contains("<dd>Draft</dd>", html);
				Assert.Contains("<dd>Published</dd>", html);
				Assert.Contains("<dd>Cancelled</dd>", html);
				Assert.Contains($"<dd>{OtherEmail}</dd>", html);
				Assert.Contains($"<dd>{OwnerEmail}</dd>", html);
			}
		}

		foreach (var invalid in new[] { "11", "abc", "0" })
		{
			var refused = await admin.GetAsync($"/Admin/Events?pageSize={invalid}");
			Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
			Assert.Contains("Invalid Page Size", await refused.Content.ReadAsStringAsync());
		}

		var last = await (await admin.GetAsync("/Admin/Events?page=999&pageSize=25")).Content.ReadAsStringAsync();
		Assert.Contains("Showing 51–57 of 57 Events.", last);
		Assert.Contains("Page 3 of 3", last);
		Assert.Equal(rows.Skip(50).Select(row => row.Title), CardTitles(last));
		var first = await (await admin.GetAsync("/Admin/Events?page=-4&pageSize=25")).Content.ReadAsStringAsync();
		Assert.Contains("Showing 1–25 of 57 Events.", first);

		var target = rows.Skip(25).Take(25).First(row => row.Status == EventStatus.Published);
		var page2 = await (await admin.GetAsync("/Admin/Events?page=2&pageSize=25")).Content.ReadAsStringAsync();
		Assert.Contains($"/Admin/CancelEvent/{target.Id}?page=2&amp;pageSize=25", page2);
		var token = await FormTokenAsync(admin, "/Admin/Events?page=2&pageSize=25");
		var fields = new Dictionary<string, string> { ["__RequestVerificationToken"] = token };
		var post = await SendFormAsync(admin, $"/Admin/CancelEvent/{target.Id}?page=2&pageSize=25", fields);
		var destination = Location(post);
		Assert.Equal("/Admin/Events", destination.AbsolutePath);
		var query = QueryHelpers.ParseQuery(destination.Query);
		Assert.Equal("2", query["page"].ToString());
		Assert.Equal("25", query["pageSize"].ToString());

		var saved = await ReadEventAsync(database, target.Id);
		Assert.Equal(EventStatus.Cancelled, saved.Status);
		Assert.Equal(target.OrganizerId, saved.OrganizerId);
		var followUp = await (await admin.GetAsync(destination.PathAndQuery)).Content.ReadAsStringAsync();
		Assert.Contains($"{target.Title} was cancelled by an Administrator.", followUp);
		Assert.Contains("Showing 26–50 of 57 Events.", followUp);
	}

	// ---- Lesson 8 exercises ----

	// Exercise 1: the Administrator card shows the current Registration count projected in SQL.
	[Fact]
	public async Task Exercise_AdminEvents_ShowDerivedRegistrationCount()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, otherId) = await AccountsAsync(host);
		await GrantAdministratorAsync(host, OwnerEmail);
		var categoryId = await CategoryAsync(database);
		var eventId = await EventAsync(database, categoryId, otherId, "Counted Event", EventStatus.Published);
		await using (var arrange = database.CreateContext())
		{
			var participantId = await arrange.Users.Where(u => u.Email == ParticipantEmail).Select(u => u.Id).SingleAsync();
			var now = FixedClock().GetLocalNow().DateTime;
			arrange.Registrations.AddRange(
				new Registration { UserId = participantId, EventId = eventId, CreatedAt = now },
				new Registration { UserId = ownerId, EventId = eventId, CreatedAt = now });
			await arrange.SaveChangesAsync();
		}

		using var admin = Browser(host);
		await SignInAsync(admin, OwnerEmail);
		var html = await (await admin.GetAsync("/Admin/Events")).Content.ReadAsStringAsync();
		Assert.Matches(@"Counted Event</h2>[\s\S]*?<dt>Current registrations</dt><dd>2</dd>", html);

		using var participant = Browser(host);
		await SignInAsync(participant, ParticipantEmail);
		Assert.Equal("/Account/AccessDenied", Location(await participant.GetAsync("/Admin/Events")).AbsolutePath);
	}

	// Exercise 2: two participants for a dual-role read; an ordinary Organizer gets no private data.
	[Fact]
	public async Task Exercise_DualRoleSeesAllParticipants_OrdinaryOrganizerSeesNone()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, _) = await AccountsAsync(host);
		var categoryId = await CategoryAsync(database);
		var eventId = await EventAsync(database, categoryId, ownerId, "Two Participant Event", EventStatus.Published);
		await using (var arrange = database.CreateContext())
		{
			var participantId = await arrange.Users.Where(u => u.Email == ParticipantEmail).Select(u => u.Id).SingleAsync();
			var now = FixedClock().GetLocalNow().DateTime;
			arrange.Registrations.AddRange(
				new Registration { UserId = participantId, EventId = eventId, CreatedAt = now.AddHours(-2) },
				new Registration { UserId = ownerId, EventId = eventId, CreatedAt = now.AddHours(-1) });
			await arrange.SaveChangesAsync();
		}

		using var ordinary = Browser(host);
		await SignInAsync(ordinary, OtherEmail);
		var refused = await ordinary.GetAsync($"/Events/Registrations/{eventId}");
		Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
		var refusedHtml = await refused.Content.ReadAsStringAsync();
		Assert.DoesNotContain(ParticipantEmail, refusedHtml);
		Assert.DoesNotContain(OwnerEmail, refusedHtml);
		Assert.DoesNotContain("Current Participants", refusedHtml);

		await GrantAdministratorAsync(host, OtherEmail);
		using var dualRole = Browser(host);
		await SignInAsync(dualRole, OtherEmail);
		var allowed = await dualRole.GetAsync($"/Events/Registrations/{eventId}");
		Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
		var html = await allowed.Content.ReadAsStringAsync();
		Assert.Matches(@"Current registrations</dt>\s*<dd>2</dd>", html);
		Assert.Matches(@"Remaining capacity</dt>\s*<dd>28</dd>", html);
		Assert.Contains(ParticipantEmail, html);
		Assert.Contains(OwnerEmail, html);
		Assert.Equal(2, Regex.Matches(html, "<article class=\"management-card\">").Count);
	}

	// Exercise 3: Category name boundaries and the trimmed canonical value.
	[Theory]
	[InlineData("whitespace")]
	[InlineData("too-long")]
	[InlineData("padded")]
	public async Task Exercise_CategoryInputBoundaries_AndTrimming(string kind)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		await AccountsAsync(host);
		await GrantAdministratorAsync(host, OwnerEmail);
		await CategoryAsync(database);
		using var admin = Browser(host);
		await SignInAsync(admin, OwnerEmail);
		var fields = new Dictionary<string, string>
		{
			["Name"] = kind switch { "whitespace" => "   ", "too-long" => new string('C', 101), _ => "  Robotics Club  " },
			["__RequestVerificationToken"] = await FormTokenAsync(admin, "/AdminCategories/Create")
		};

		var response = await SendFormAsync(admin, "/AdminCategories/Create", fields);
		await using var verify = database.CreateContext();
		var names = await verify.Categories.AsNoTracking().Select(category => category.Name).ToListAsync();
		if (kind == "padded")
		{
			Assert.Equal("/AdminCategories", Location(response).AbsolutePath);
			Assert.Contains("Robotics Club", names);
			Assert.Equal(2, names.Count);
			return;
		}

		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		var html = await response.Content.ReadAsStringAsync();
		Assert.Contains(kind == "whitespace" ? "The Category name field is required." : "maximum length of 100", html);
		Assert.Equal(new[] { "Academic" }, names);
	}

	// Exercise 4: neither the confirmation GET nor a direct POST damages a referenced Category or its Event.
	[Fact]
	public async Task Exercise_CategoryDeletion_PreservesReferencedEvent()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = CreateHost(database, FixedClock());
		var (ownerId, _) = await AccountsAsync(host);
		await GrantAdministratorAsync(host, OwnerEmail);
		var referencedId = await CategoryAsync(database);
		var eventId = await EventAsync(database, referencedId, ownerId, "Referencing Event", EventStatus.Published);
		var eventBefore = EventFields(await ReadEventAsync(database, eventId));
		int unusedId;
		await using (var arrange = database.CreateContext())
		{
			var unused = new Category { Name = "Unused Workshop Category" };
			arrange.Categories.Add(unused);
			await arrange.SaveChangesAsync();
			unusedId = unused.Id;
		}

		using var admin = Browser(host);
		await SignInAsync(admin, OwnerEmail);
		var confirmation = await (await admin.GetAsync($"/AdminCategories/Delete/{referencedId}")).Content.ReadAsStringAsync();
		Assert.Contains("cannot be deleted", confirmation);
		Assert.DoesNotContain("Permanently Delete Category", confirmation);

		var fields = new Dictionary<string, string>
		{
			["__RequestVerificationToken"] = await FormTokenAsync(admin, $"/AdminCategories/Delete/{unusedId}")
		};
		var direct = await SendFormAsync(admin, $"/AdminCategories/DeleteConfirmed/{referencedId}", fields);
		Assert.Equal("/AdminCategories", Location(direct).AbsolutePath);
		await using (var check = database.CreateContext())
		{
			Assert.True(await check.Categories.AnyAsync(category => category.Id == referencedId));
			Assert.True(await check.Categories.AnyAsync(category => category.Id == unusedId)); // GET never deletes.
		}
		Assert.Equal(eventBefore, EventFields(await ReadEventAsync(database, eventId)));

		var removed = await SendFormAsync(admin, $"/AdminCategories/DeleteConfirmed/{unusedId}", fields);
		Assert.Equal("/AdminCategories", Location(removed).AbsolutePath);
		await using (var final = database.CreateContext())
		{
			Assert.False(await final.Categories.AnyAsync(category => category.Id == unusedId));
		}
		Assert.Equal(eventBefore, EventFields(await ReadEventAsync(database, eventId)));
		var list = await (await admin.GetAsync("/AdminCategories")).Content.ReadAsStringAsync();
		Assert.Contains("Unused Workshop Category was deleted.", list);
	}
}
