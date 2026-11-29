using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CampusEvents.Tests;

// Test-only endpoint, registered only by test hosts that add this assembly as an application part.
// It produces an unexpected fault so the non-Development exception handler can be exercised.
[ApiController]
[Route("__test-only/fault")]
[AllowAnonymous]
public sealed class TestOnlyFaultController : ControllerBase
{
	public const string SecretDetail = "Fictional fault detail L9-SECRET-STACK";

	[HttpGet]
	public IActionResult Get() => throw new InvalidOperationException(SecretDetail);
}
