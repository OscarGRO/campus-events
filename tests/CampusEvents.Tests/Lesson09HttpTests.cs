using System.Collections.Concurrent;
using System.Net;
using CampusEvents.Data;
using CampusEvents.Models;
using CampusEvents.Security;
using CampusEvents.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace CampusEvents.Tests;

// Lesson 9 hardening regressions. A partial of OrganizerEventHttpTests so the established host,
// account, Event, sign-in and antiforgery helpers are reused rather than duplicated.
public partial class OrganizerEventHttpTests
{
	private const string ClientAddressHeader = "X-Test-Client-Address";
	private const string HttpLoggingCategory = "Microsoft.AspNetCore.HttpLogging.HttpLoggingMiddleware";

	// ---------- test infrastructure ----------

	private sealed class CapturingLoggerProvider : ILoggerProvider
	{
		public ConcurrentQueue<(string Category, string Text)> Entries { get; } = new();

		public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, this);

		public void Dispose()
		{
		}

		public IReadOnlyList<string> For(string categoryPrefix) =>
			Entries.Where(entry => entry.Category.StartsWith(categoryPrefix, StringComparison.Ordinal))
				.Select(entry => entry.Text).ToList();

		private sealed class CapturingLogger : ILogger
		{
			private readonly string _category;
			private readonly CapturingLoggerProvider _owner;

			public CapturingLogger(string category, CapturingLoggerProvider owner)
			{
				_category = category;
				_owner = owner;
			}

			public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

			public bool IsEnabled(LogLevel logLevel) => true;

			public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
				Func<TState, Exception?, string> formatter)
			{
				var text = formatter(state, exception);
				if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
				{
					text += " | " + string.Join("; ", pairs.Select(pair => $"{pair.Key}={pair.Value}"));
				}
				_owner.Entries.Enqueue((_category, text));
			}
		}
	}

	// Test-only: lets a request choose its remote address so rate-limit partitions can be exercised.
	private sealed class TestClientAddressStartupFilter : IStartupFilter
	{
		public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
		{
			app.Use(async (context, nextMiddleware) =>
			{
				if (context.Request.Headers.TryGetValue(ClientAddressHeader, out var value) &&
					IPAddress.TryParse(value.ToString(), out var address))
				{
					context.Connection.RemoteIpAddress = address;
				}
				await nextMiddleware();
			});
			next(app);
		};
	}

	private static WebApplicationFactory<Program> HardenedHost(IsolatedSqlServerDatabase database, TimeProvider clock,
		CapturingLoggerProvider? logs = null, int permitLimit = 1000, int windowSeconds = 60)
	{
		return CreateHost(database, clock, new Dictionary<string, string?>
		{
			["RateLimiting:AccountPost:PermitLimit"] = permitLimit.ToString(),
			["RateLimiting:AccountPost:WindowSeconds"] = windowSeconds.ToString()
		}, services =>
		{
			if (logs is not null)
			{
				services.AddSingleton<ILoggerProvider>(logs);
				services.AddLogging(logging => logging.AddFilter(HttpLoggingCategory, LogLevel.Information));
			}
			services.AddSingleton<IStartupFilter, TestClientAddressStartupFilter>();
			services.AddControllersWithViews().AddApplicationPart(typeof(TestOnlyFaultController).Assembly);
		});
	}

	private static Task<HttpResponseMessage> PostFromAsync(HttpClient browser, string path,
		Dictionary<string, string> fields, string clientAddress)
	{
		var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
		request.Headers.Add(ClientAddressHeader, clientAddress);
		return browser.SendAsync(request);
	}

	private static TimeZoneInfo UtcMinus4() => TimeZoneInfo.CreateCustomTimeZone("CemsFixedUtcMinus4",
		TimeSpan.FromHours(-4), "CEMS fixed UTC-04 test zone", "CEMS fixed UTC-04 test zone");

	// ---------- production-safe unexpected-error boundary ----------

	[Fact]
	public async Task UnexpectedFault_AndDirectErrorRoute_ReturnGeneric500()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = HardenedHost(database, FixedClock());
		using var browser = Browser(host);

		var fault = await browser.GetAsync("/__test-only/fault");
		Assert.Equal(HttpStatusCode.InternalServerError, fault.StatusCode);
		var faultHtml = await fault.Content.ReadAsStringAsync();
		Assert.Contains("Something went wrong", faultHtml);
		Assert.Contains("Return to Events", faultHtml);
		Assert.DoesNotContain(TestOnlyFaultController.SecretDetail, faultHtml);
		Assert.DoesNotContain("InvalidOperationException", faultHtml);
		Assert.DoesNotContain("Database=", faultHtml);

		var direct = await browser.GetAsync("/Home/Error");
		Assert.Equal(HttpStatusCode.InternalServerError, direct.StatusCode);
		Assert.Contains("Something went wrong", await direct.Content.ReadAsStringAsync());
	}

	// ---------- account-form request budget ----------

	[Fact]
	public async Task AccountPosts_RateLimit_AllowsRefusesAndRecovers()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		using var host = HardenedHost(database, FixedClock(), permitLimit: 2, windowSeconds: 3);
		var (ownerId, _) = await AccountsAsync(host);
		var categoryId = await CategoryAsync(database);
		var eventId = await EventAsync(database, categoryId, ownerId, "Unthrottled Registration", EventStatus.Published);
		using var browser = Browser(host);
		var loginToken = await FormTokenAsync(browser, "/Account/Login");
		Dictionary<string, string> LoginFields(string password) => new()
		{
			["Email"] = ParticipantEmail, ["Password"] = password, ["ReturnUrl"] = "/Participant",
			["__RequestVerificationToken"] = loginToken
		};

		// Stage 1: two allowed POSTs in partition A keep the normal (generic) Identity result.
		for (var attempt = 0; attempt < 2; attempt++)
		{
			var allowed = await PostFromAsync(browser, "/Account/Login", LoginFields("WrongPassword1"), "10.9.0.1");
			Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
			Assert.Contains("Invalid login attempt.", await allowed.Content.ReadAsStringAsync());
		}

		// Stage 2: the budget is exhausted; HTTP 429 with a safe message and retry metadata.
		var refused = await PostFromAsync(browser, "/Account/Login", LoginFields(Password), "10.9.0.1");
		Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
		Assert.Equal("Too many attempts. Please try again later.", await refused.Content.ReadAsStringAsync());
		Assert.True(refused.Headers.TryGetValues("Retry-After", out var retryValues));
		var retryAfter = int.Parse(retryValues!.Single());

		// Stage 3: account creation has its own budget; once exhausted a create writes no user row.
		var registerToken = await FormTokenAsync(browser, "/Account/Register");
		Dictionary<string, string> RegisterFields(string email) => new()
		{
			["DisplayName"] = "Rate Limit Tester", ["Email"] = email, ["Password"] = Password,
			["ConfirmPassword"] = Password, ["__RequestVerificationToken"] = registerToken
		};
		for (var attempt = 0; attempt < 2; attempt++)
		{
			var duplicate = await PostFromAsync(browser, "/Account/Register", RegisterFields(ParticipantEmail), "10.9.0.1");
			Assert.Equal(HttpStatusCode.OK, duplicate.StatusCode); // Duplicate email: normal validation result.
		}
		var rejectedCreate = await PostFromAsync(browser, "/Account/Register",
			RegisterFields("ratelimit-new@example.test"), "10.9.0.1");
		Assert.Equal(HttpStatusCode.TooManyRequests, rejectedCreate.StatusCode);
		await using (var check = database.CreateContext())
		{
			Assert.False(await check.Users.AnyAsync(user => user.Email == "ratelimit-new@example.test"));
		}

		// A different partition still has its own budget.
		var otherPartition = await PostFromAsync(browser, "/Account/Login", LoginFields("WrongPassword1"), "10.9.0.2");
		Assert.Equal(HttpStatusCode.OK, otherPartition.StatusCode);

		// The Participant Event-registration POST is not under the account-form policy.
		using var participant = Browser(host);
		await SignInAsync(participant, ParticipantEmail);
		var eventFields = new Dictionary<string, string>
		{
			["__RequestVerificationToken"] = await FormTokenAsync(participant, "/Participant")
		};
		for (var attempt = 0; attempt < 4; attempt++)
		{
			var registration = await PostFromAsync(participant, $"/Registrations/Register/{eventId}", eventFields, "10.9.0.1");
			Assert.NotEqual(HttpStatusCode.TooManyRequests, registration.StatusCode);
		}

		// Stage 4: after the short test window replenishes, the same partition is served normally again.
		await Task.Delay(TimeSpan.FromSeconds(retryAfter) + TimeSpan.FromMilliseconds(500));
		var recovered = await PostFromAsync(browser, "/Account/Login", LoginFields(Password), "10.9.0.1");
		Assert.Equal(HttpStatusCode.Redirect, recovered.StatusCode);
		Assert.Equal("/Participant", Location(recovered).AbsolutePath);
	}

	// ---------- metadata-only HTTP logging ----------

	[Fact]
	public async Task HttpLogging_RecordsMetadataOnly_ForOk429And500()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var logs = new CapturingLoggerProvider();
		using var host = HardenedHost(database, FixedClock(), logs, permitLimit: 1, windowSeconds: 60);
		await AccountsAsync(host);
		using var browser = Browser(host);
		const string querySecret = "QuerySecretL9";
		const string passwordSecret = "FictionalPass!L9x";

		Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync($"/Events?search={querySecret}")).StatusCode);
		var token = await FormTokenAsync(browser, "/Account/Login");
		var fields = new Dictionary<string, string>
		{
			["Email"] = ParticipantEmail, ["Password"] = passwordSecret, ["__RequestVerificationToken"] = token
		};
		Assert.Equal(HttpStatusCode.OK, (await PostFromAsync(browser, "/Account/Login", fields, "10.9.1.1")).StatusCode);
		Assert.Equal(HttpStatusCode.TooManyRequests,
			(await PostFromAsync(browser, "/Account/Login", fields, "10.9.1.1")).StatusCode);
		Assert.Equal(HttpStatusCode.InternalServerError, (await browser.GetAsync("/__test-only/fault")).StatusCode);

		var http = logs.For(HttpLoggingCategory);
		Assert.NotEmpty(http); // Logging was enabled and captured: absence checks below are meaningful.
		Assert.Contains(http, entry => entry.Contains("GET") && entry.Contains("/Events") && entry.Contains("200"));
		Assert.Contains(http, entry => entry.Contains("POST") && entry.Contains("/Account/Login") && entry.Contains("429"));
		Assert.Contains(http, entry => entry.Contains("/__test-only/fault") && entry.Contains("500"));
		Assert.Contains(http, entry => entry.Contains("Duration"));

		var combined = string.Join("\n", http);
		Assert.DoesNotContain(querySecret, combined);
		Assert.DoesNotContain(passwordSecret, combined);
		Assert.DoesNotContain(token, combined);
		Assert.DoesNotContain(".AspNetCore.Identity", combined); // No cookie names or values.
		Assert.DoesNotContain(".AspNetCore.Antiforgery", combined);
		Assert.DoesNotContain(ParticipantEmail, combined);
		Assert.DoesNotContain(TestOnlyFaultController.SecretDetail, combined);
	}

	// ---------- bounded security events ----------

	[Fact]
	public async Task SecurityEvents_AreBoundedAndUseServerResolvedActor()
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var logs = new CapturingLoggerProvider();
		using var host = HardenedHost(database, FixedClock(), logs);
		var (ownerId, otherId) = await AccountsAsync(host);
		await GrantAdministratorAsync(host, OwnerEmail);
		var categoryId = await CategoryAsync(database);
		var eventId = await EventAsync(database, categoryId, ownerId, "Roster Secret Event", EventStatus.Published);
		string participantId;
		await using (var arrange = database.CreateContext())
		{
			participantId = await arrange.Users.Where(u => u.Email == ParticipantEmail).Select(u => u.Id).SingleAsync();
			arrange.Registrations.Add(new Registration
			{
				UserId = participantId, EventId = eventId, CreatedAt = FixedClock().GetLocalNow().DateTime
			});
			await arrange.SaveChangesAsync();
		}

		// (a) An ordinary Organizer asks for a foreign roster: 404, no roster, a bounded denial event.
		using var ordinary = Browser(host);
		await SignInAsync(ordinary, OtherEmail);
		var denied = await ordinary.GetAsync($"/Events/Registrations/{eventId}");
		Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
		Assert.DoesNotContain(ParticipantEmail, await denied.Content.ReadAsStringAsync());

		// (b) An Administrator grants Organizer; a forged ActorId in the body must not reach the log.
		using var admin = Browser(host);
		await SignInAsync(admin, OwnerEmail);
		var fields = new Dictionary<string, string>
		{
			["ActorId"] = "forged-actor-id",
			["__RequestVerificationToken"] = await FormTokenAsync(admin, "/AdminUsers")
		};
		Assert.Equal("/AdminUsers", Location(await SendFormAsync(admin, $"/AdminUsers/GrantOrganizer/{participantId}", fields)).AbsolutePath);
		Assert.Equal("/AdminUsers", Location(await SendFormAsync(admin, $"/AdminUsers/GrantOrganizer/{participantId}", fields)).AbsolutePath);

		// (c) A controlled unexpected fault.
		Assert.Equal(HttpStatusCode.InternalServerError, (await admin.GetAsync("/__test-only/fault")).StatusCode);

		var security = logs.For("CampusEvents.").Where(entry => entry.StartsWith("Security action")).ToList();
		Assert.Contains(security, entry => entry.Contains("RosterRead") && entry.Contains(otherId) &&
			entry.Contains($"Event/{eventId}") && entry.Contains("DeniedOrMissing"));
		Assert.Single(security, entry => entry.Contains("OrganizerGrant") && entry.Contains(": Succeeded;"));
		Assert.Single(security, entry => entry.Contains("OrganizerGrant") && entry.Contains("RejectedAlreadyOrganizer"));
		Assert.All(security.Where(entry => entry.Contains("OrganizerGrant")), entry =>
		{
			Assert.Contains($"by {ownerId}", entry);
			Assert.Contains($"User/{participantId}", entry);
		});

		var securityText = string.Join("\n", security);
		Assert.DoesNotContain("forged-actor-id", securityText);
		Assert.DoesNotContain(ParticipantEmail, securityText);
		Assert.DoesNotContain("Roster Secret Event", securityText);
		Assert.DoesNotContain(Password, string.Join("\n", logs.Entries.Select(entry => entry.Text)));
	}

	// ---------- application time policy ----------

	[Fact]
	public void ZonedTimeProvider_UsesConfiguredZone_NotHostZone()
	{
		var host = new FakeTimeProvider(new DateTimeOffset(2026, 4, 15, 16, 0, 0, TimeSpan.Zero));
		host.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("HostUtcPlus9", TimeSpan.FromHours(9),
			"Host UTC+09", "Host UTC+09"));
		var application = new ZonedTimeProvider(UtcMinus4(), host);

		Assert.Equal(new DateTime(2026, 4, 16, 1, 0, 0), host.GetLocalNow().DateTime);
		Assert.Equal(new DateTime(2026, 4, 15, 12, 0, 0), application.GetLocalNow().DateTime);
		Assert.Equal(host.GetUtcNow(), application.GetUtcNow());
	}

	private sealed class StubEnvironment : IHostEnvironment
	{
		public StubEnvironment(string name) => EnvironmentName = name;
		public string EnvironmentName { get; set; }
		public string ApplicationName { get; set; } = "CampusEvents";
		public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
		public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
	}

	[Fact]
	public void ApplicationClock_RequiresAZoneInProduction_AndRejectsUnknownZones()
	{
		static IConfiguration Settings(string? zone) => new ConfigurationBuilder()
			.AddInMemoryCollection(new Dictionary<string, string?> { [ApplicationClock.TimeZoneSettingKey] = zone })
			.Build();

		Assert.Throws<InvalidOperationException>(() =>
			ApplicationClock.Create(Settings(null), new StubEnvironment(Environments.Production)));
		Assert.Throws<TimeZoneNotFoundException>(() =>
			ApplicationClock.Create(Settings("No/Such_Zone"), new StubEnvironment(Environments.Production)));
		Assert.Same(TimeProvider.System,
			ApplicationClock.Create(Settings(null), new StubEnvironment(Environments.Development)));
		var configured = ApplicationClock.Create(Settings("UTC"), new StubEnvironment(Environments.Production));
		Assert.Equal(TimeSpan.Zero, configured.LocalTimeZone.BaseUtcOffset);
	}

	[Theory]
	[InlineData(0, false)]
	[InlineData(1, true)]
	public async Task Publish_UsesTheApplicationZone_WhenTheHostZoneDiffers(int offsetSeconds, bool accepted)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var hostClock = new FakeTimeProvider(new DateTimeOffset(2026, 4, 15, 16, 0, 0, TimeSpan.Zero));
		hostClock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("HostUtcPlus9", TimeSpan.FromHours(9),
			"Host UTC+09", "Host UTC+09")); // Host-local "now" would be 2026-04-16 01:00.
		var applicationClock = new ZonedTimeProvider(UtcMinus4(), hostClock); // Application "now": 2026-04-15 12:00.
		using var host = CreateHost(database, applicationClock);
		var (ownerId, _) = await AccountsAsync(host);
		var categoryId = await CategoryAsync(database);
		var id = await EventAsync(database, categoryId, ownerId, "Zone Boundary Draft", EventStatus.Draft);
		await SetStartAsync(database, id, new DateTime(2026, 4, 15, 12, 0, 0).AddSeconds(offsetSeconds));
		using var browser = Browser(host);
		await SignInAsync(browser, OwnerEmail);

		Assert.Equal("/Events/Manage", Location(await CommandAsync(browser, $"/Events/Publish/{id}")).AbsolutePath);
		Assert.Equal(accepted ? EventStatus.Published : EventStatus.Draft, (await ReadEventAsync(database, id)).Status);
	}

	// ---------- controlled cross-workflow interleavings on the shared Event-row lock ----------

	private sealed class HeldEventLock : IAsyncDisposable
	{
		private readonly SqlConnection _connection;
		private readonly SqlTransaction _transaction;
		private bool _completed;

		private HeldEventLock(SqlConnection connection, SqlTransaction transaction, int sessionId)
		{
			_connection = connection;
			_transaction = transaction;
			SessionId = sessionId;
		}

		public int SessionId { get; }

		// Session A: open a transaction and take the same UPDLOCK, HOLDLOCK the application writers use.
		public static async Task<HeldEventLock> AcquireAsync(string connectionString, int eventId)
		{
			var connection = new SqlConnection(connectionString);
			await connection.OpenAsync();
			var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
			await using var spid = new SqlCommand("SELECT @@SPID", connection, transaction);
			var sessionId = Convert.ToInt32(await spid.ExecuteScalarAsync());
			await using var take = new SqlCommand(
				"SELECT [Id] FROM [Events] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = @id", connection, transaction);
			take.Parameters.AddWithValue("@id", eventId);
			Assert.NotNull(await take.ExecuteScalarAsync());
			return new HeldEventLock(connection, transaction, sessionId);
		}

		public async Task ExecuteAsync(string sql, params SqlParameter[] parameters)
		{
			await using var command = new SqlCommand(sql, _connection, _transaction);
			command.Parameters.AddRange(parameters);
			await command.ExecuteNonQueryAsync();
		}

		public async Task CommitAsync()
		{
			await _transaction.CommitAsync();
			_completed = true;
		}

		public async ValueTask DisposeAsync()
		{
			if (!_completed)
			{
				try { await _transaction.RollbackAsync(); } catch (InvalidOperationException) { }
			}
			await _transaction.DisposeAsync();
			await _connection.DisposeAsync();
		}
	}

	// Observes SQL Server lock wait state instead of guessing with elapsed time.
	private static async Task WaitUntilBlockedByAsync(string connectionString, int holderSessionId)
	{
		await using var connection = new SqlConnection(connectionString);
		await connection.OpenAsync();
		var deadline = DateTime.UtcNow.AddSeconds(15);
		while (DateTime.UtcNow < deadline)
		{
			await using var probe = new SqlCommand(
				"SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id = @spid", connection);
			probe.Parameters.AddWithValue("@spid", holderSessionId);
			if (Convert.ToInt32(await probe.ExecuteScalarAsync()) > 0)
			{
				return;
			}
			await Task.Delay(50);
		}
		Assert.Fail($"INCONCLUSIVE: no request was observed waiting on the held Event lock (session {holderSessionId}).");
	}

	[Theory]
	[InlineData("publish", "lock-first")]
	[InlineData("publish", "command-first")]
	[InlineData("cancel", "lock-first")]
	[InlineData("cancel", "command-first")]
	[InlineData("admin-cancel", "lock-first")]
	[InlineData("admin-cancel", "command-first")]
	[InlineData("registration-cancel", "lock-first")]
	[InlineData("registration-cancel", "command-first")]
	[InlineData("register", "lock-first")]
	[InlineData("register", "command-first")]
	public async Task LifecycleWriters_ShareTheEventLock_InBothOrders(string pair, string order)
	{
		await using var database = await IsolatedSqlServerDatabase.CreateAsync();
		var clock = FixedClock();
		var now = clock.GetLocalNow().DateTime; // 2026-04-15 12:00, fixed UTC-04 test zone.
		using var host = CreateHost(database, clock);
		var (ownerId, otherId) = await AccountsAsync(host);
		if (pair == "admin-cancel") await GrantAdministratorAsync(host, OtherEmail);
		var categoryId = await CategoryAsync(database);
		var id = await EventAsync(database, categoryId, ownerId, "Coordinated Event",
			pair == "publish" ? EventStatus.Draft : EventStatus.Published); // Starts 2026-05-01 10:00.
		var originalStart = (await ReadEventAsync(database, id)).StartDateTime;
		string participantId;
		int? registrationId = null;
		await using (var arrange = database.CreateContext())
		{
			participantId = await arrange.Users.Where(u => u.Email == ParticipantEmail).Select(u => u.Id).SingleAsync();
			if (pair == "registration-cancel")
			{
				var row = new Registration { UserId = participantId, EventId = id, CreatedAt = now.AddDays(-1) };
				arrange.Registrations.Add(row);
				await arrange.SaveChangesAsync();
				registrationId = row.Id;
			}
		}

		using var owner = Browser(host);
		await SignInAsync(owner, OwnerEmail);
		using var actor = Browser(host);
		await SignInAsync(actor, pair switch
		{
			"publish" or "cancel" => OwnerEmail,
			"admin-cancel" => OtherEmail,
			_ => ParticipantEmail
		});
		var path = pair switch
		{
			"publish" => $"/Events/Publish/{id}",
			"cancel" => $"/Events/Cancel/{id}",
			"admin-cancel" => $"/Admin/CancelEvent/{id}",
			"registration-cancel" => $"/Registrations/Cancel/{registrationId}",
			_ => $"/Registrations/Register/{id}"
		};
		var fields = new Dictionary<string, string>
		{
			["__RequestVerificationToken"] = await FormTokenAsync(actor, "/Participant")
		};

		async Task<int> CurrentRegistrationsAsync()
		{
			await using var db = database.CreateContext();
			return await db.Registrations.CountAsync(r => r.EventId == id);
		}

		if (order == "lock-first")
		{
			// A competing writer (session A) holds the Event row; the command (B) must wait, then decide on A's commit.
			var pastStart = now.AddHours(-2);
			HttpResponseMessage response;
			await using (var holder = await HeldEventLock.AcquireAsync(database.ConnectionString, id))
			{
				var pending = SendFormAsync(actor, path, fields);
				await WaitUntilBlockedByAsync(database.ConnectionString, holder.SessionId);
				Assert.False(pending.IsCompleted);
				if (pair == "register")
				{
					await holder.ExecuteAsync("UPDATE [Events] SET [Status] = @status WHERE [Id] = @id",
						new SqlParameter("@status", (int)EventStatus.Cancelled), new SqlParameter("@id", id));
				}
				else
				{
					await holder.ExecuteAsync(
						"UPDATE [Events] SET [StartDateTime] = @start, [EndDateTime] = @end WHERE [Id] = @id",
						new SqlParameter("@start", pastStart), new SqlParameter("@end", pastStart.AddHours(1)),
						new SqlParameter("@id", id));
				}
				await holder.CommitAsync();
				response = await pending.WaitAsync(TimeSpan.FromSeconds(30));
			}

			var saved = await ReadEventAsync(database, id);
			switch (pair)
			{
				case "publish":
					Assert.Equal("/Events/Manage", Location(response).AbsolutePath);
					Assert.Equal(EventStatus.Draft, saved.Status); // No stale publication.
					break;
				case "cancel":
					Assert.Equal("/Events/Manage", Location(response).AbsolutePath);
					Assert.Equal(EventStatus.Published, saved.Status);
					break;
				case "admin-cancel":
					Assert.Equal("/Admin/Events", Location(response).AbsolutePath);
					Assert.Equal(EventStatus.Published, saved.Status);
					Assert.Equal(ownerId, saved.OrganizerId);
					break;
				case "registration-cancel":
					Assert.Equal("/Registrations/Mine", Location(response).AbsolutePath);
					Assert.Equal(1, await CurrentRegistrationsAsync()); // Refused: the row is still present.
					break;
				default:
					Assert.Equal("/Events", Location(response).AbsolutePath); // Unavailable after the cancellation.
					Assert.Equal(0, await CurrentRegistrationsAsync());
					break;
			}
			if (pair != "register") Assert.Equal(pastStart, saved.StartDateTime);
			return;
		}

		// command-first: the command commits first; the competing writer then sees that committed state.
		var commandResponse = await SendFormAsync(actor, path, fields);
		Assert.Equal(HttpStatusCode.Redirect, commandResponse.StatusCode);
		if (pair == "register")
		{
			// Register first, then the Organizer's lifecycle change (Cancel) on the same Event.
			Assert.Equal($"/Events/Details/{id}", Location(commandResponse).AbsolutePath);
			Assert.Equal("/Events/Manage", Location(await CommandAsync(owner, $"/Events/Cancel/{id}")).AbsolutePath);
			var cancelled = await ReadEventAsync(database, id);
			Assert.Equal(EventStatus.Cancelled, cancelled.Status);
			Assert.Equal(1, await CurrentRegistrationsAsync()); // One current row, never above Capacity.
			Assert.True(await CurrentRegistrationsAsync() <= cancelled.Capacity);
			return;
		}
		var editFields = ValidFields(categoryId, await FormTokenAsync(owner, "/Events/Create"));
		editFields["Title"] = "Coordinated Event";
		editFields["StartDateTime"] = "2026-05-09T10:00";
		editFields["EndDateTime"] = "2026-05-09T12:00";
		var editResponse = await SendFormAsync(owner, $"/Events/Edit/{id}", editFields);
		Assert.Equal("/Events/Manage", Location(editResponse).AbsolutePath);
		var afterEdit = await ReadEventAsync(database, id);

		switch (pair)
		{
			case "publish":
				Assert.Equal(EventStatus.Published, afterEdit.Status);
				Assert.Equal(new DateTime(2026, 5, 9, 10, 0, 0), afterEdit.StartDateTime); // Published Edit allowed.
				break;
			case "cancel":
			case "admin-cancel":
				Assert.Equal(EventStatus.Cancelled, afterEdit.Status);
				Assert.Equal(originalStart, afterEdit.StartDateTime); // Cancelled Event refuses the later Edit.
				Assert.Equal(ownerId, afterEdit.OrganizerId);
				break;
			case "registration-cancel":
				Assert.Equal(0, await CurrentRegistrationsAsync());
				Assert.Equal(new DateTime(2026, 5, 9, 10, 0, 0), afterEdit.StartDateTime);
				break;
		}
	}
}
