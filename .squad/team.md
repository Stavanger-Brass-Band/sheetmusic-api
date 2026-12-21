# Squad Team

> sheetmusic-api

## Coordinator

| Name | Role | Notes |
|------|------|-------|
| Squad | Coordinator | Routes work, enforces handoffs and reviewer gates. |

## Members

| Name | Role | Charter | Status |
|------|------|---------|--------|
| Marsalis | Lead | .squad/agents/marsalis/charter.md | 🏗️ Lead |
| Gillespie | API Dev | .squad/agents/gillespie/charter.md | 🔧 Backend |
| Baadsvik | Data Engineer | .squad/agents/baadsvik/charter.md | 📊 Data |
| Hardenberger | Platform | .squad/agents/hardenberger/charter.md | ⚙️ Platform |
| Helseth | Tester | .squad/agents/helseth/charter.md | 🧪 Tester |
| Scribe | Session Logger | .squad/agents/scribe/charter.md | 📋 Silent |
| Ralph | Work Monitor | .squad/agents/ralph/charter.md | 🔄 Monitor |
| Rai | RAI Reviewer | .squad/agents/rai/charter.md | 🛡️ RAI |
| Fact Checker | Fact Checker | .squad/agents/fact-checker/charter.md | 🔍 Verifier |

## Coding Agent

<!-- copilot-auto-assign: false -->

| Name | Role | Charter | Status |
|------|------|---------|--------|
| @copilot | Coding Agent | — | 🤖 Coding Agent |

### Capabilities

**🟢 Good fit — auto-route when enabled:**
- Bug fixes with clear reproduction steps
- Test coverage (adding missing tests, fixing flaky tests)
- Lint/format fixes and code style cleanup
- Dependency updates and version bumps
- Small isolated features with clear specs
- Boilerplate/scaffolding generation
- Documentation fixes and README updates

**🟡 Needs review — route to @copilot but flag for squad member PR review:**
- Medium features with clear specs and acceptance criteria
- Refactoring with existing test coverage
- API endpoint additions following established patterns
- Migration scripts with well-defined schemas

**🔴 Not suitable — route to squad member instead:**
- Architecture decisions and system design
- Multi-system integration requiring coordination
- Ambiguous requirements needing clarification
- Security-critical changes (auth, encryption, access control)
- Performance-critical paths requiring benchmarking
- Changes requiring cross-team discussion

## Project Context

- **Owner:** Leif Bjarte Johansson
- **Project:** sheetmusic-api — sheet music archive API for Stavanger Brass Band (frontend in a separate repo)
- **Stack:** .NET 11, ASP.NET Core, MediatR, Identity + JWT, EF Core / SQL Server, Azure Blob, Azure AI Search, .NET Aspire, xUnit
- **Universe:** Famous brass musicians
- **Created:** 2026-10-03
