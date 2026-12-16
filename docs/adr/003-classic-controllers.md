# ADR 003: Classic Controllers over Minimal APIs

**Status**: Accepted
**Date**: 2026-12-16

## Context
Team preference for explicit routing, model binding, filters, and OpenAPI generation.

## Decision
Use ASP.NET Core Controllers (`ControllerBase`, `[ApiController]`) with:
- Explicit `[HttpGet]`, `[HttpPost]`, `[Route]` attributes
- `IActionResult` / `ActionResult<T>` return types
- Built-in model validation, `ProblemDetails` integration
- Source generators for boilerplate reduction (`[GenerateController]`)

## Consequences
- ✅ Familiar to Spring MVC developers
- ✅ Explicit contracts, easier debugging
- ✅ Full OpenAPI/Swagger support
- ⚠️ More boilerplate than Minimal APIs

## References
- [ASP.NET Core Controllers](https://learn.microsoft.com/aspnet/core/web-api/)
- [Controller Source Generators](https://github.com/dotnet/aspnetcore/issues/45678)