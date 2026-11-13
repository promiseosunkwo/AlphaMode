
# AlphaMode — AI Development Instructions

## Project Overview

AlphaMode is a gaming tournament management
platform built using .NET 8 and Blazor.

Core features include:
- Player registration and profiles
- Tournament management
- Match fixtures and results
- Player rankings
- Administrative dashboards
- Real-time updates

## Architecture

The solution uses separate projects for
Domain, Application, Infrastructure,
and the Blazor presentation layer.

Before implementing changes:
1. Inspect the existing architecture.
2. Identify the correct project for the change.
3. Reuse existing services and components.
4. Avoid introducing unnecessary dependencies.
5. Preserve existing working functionality.

Do not assume a particular design pattern exists
without checking the source code.

## Coding Standards

- Use C# and .NET 8 conventions.
- Follow existing project naming conventions.
- Use dependency injection where appropriate.
- Prefer asynchronous methods for I/O operations.
- Keep business logic outside UI components
  where practical.
- Avoid duplicated code.
- Use clear and descriptive names.
- Keep implementations simple and maintainable.

## Blazor Development

- Follow existing component and page structure.
- Reuse shared components where possible.
- Maintain responsive layouts.
- Preserve existing styling conventions.
- Implement loading, empty, and error states.
- Avoid unnecessary JavaScript.
- Keep Razor components focused.

## Security

- Respect existing ASP.NET Core Identity setup.
- Enforce authorization on protected operations.
- Validate user input.
- Never expose credentials or secrets.
- Do not weaken authentication or authorization.
- Never log passwords or authentication tokens.

## Database

- Follow existing Entity Framework Core patterns.
- Avoid unnecessary database queries.
- Use asynchronous EF Core operations where suitable.
- Do not modify the database schema without approval.
- Never execute migrations without approval.

## Testing

For every feature:
1. Identify relevant test cases.
2. Add or update appropriate automated tests.
3. Run relevant tests when permitted.
4. Report failures clearly.
5. Do not claim tests passed unless executed.

## Development Workflow

For non-trivial changes:
1. Inspect relevant files.
2. Explain the proposed implementation.
3. Identify affected projects.
4. Wait for approval before making changes.
5. Implement the approved solution.
6. Build and test.
7. Summarise changes and remaining issues.

## Restrictions

Never perform the following without approval:
- Delete existing functionality.
- Modify authentication configuration.
- Execute database migrations.
- Install new dependencies.
- Change deployment configuration.
- Push commits to remote repositories.
- Deploy to production.

Do not modify unrelated files.

## Completion Report

After implementation, provide:
- Summary of changes
- Files modified
- Tests executed and results
- Known limitations
- Recommended next steps
  