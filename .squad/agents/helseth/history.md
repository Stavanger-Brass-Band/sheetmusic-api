# Project Context

- **Owner:** Leif Bjarte Johansson
- **Project:** sheetmusic-api — the sheet music archive API ("Notearkiv") for Stavanger Brass Band. Manages sets, parts, categories, projects, musicians and users; serves PDFs and search. A Svelte frontend lives in a separate repo.
- **Stack:** .NET 11, ASP.NET Core (MediatR/CQRS, API versioning v1/v2), ASP.NET Core Identity + JWT, EF Core on SQL Server, Azure Blob Storage, Azure AI Search, Resend email, .NET Aspire AppHost, Foundry-backed SheetMusic.Agents, xUnit + Testcontainers/Azurite. Build: `dotnet build src/SheetMusic.slnx`.
- **Current focus:** Multi-tenancy — organizations own the archive, bands own projects and musicians, roles per band/organization (spec: "Notearkiv for flere korps").
- **Created:** 2026-12-21T09:55:00+01:00

## Learnings

<!-- Append new learnings below. Each entry is something lasting about the project. -->
