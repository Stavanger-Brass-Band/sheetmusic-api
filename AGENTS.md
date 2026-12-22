# Agent instructions

## Never run the full test suite locally

GitHub Actions runs the whole suite on the pull request (`.github/workflows/pr.yml`). Running it locally too is slow, duplicate work.

Run only the test classes or methods that cover the code you changed:

```powershell
dotnet test src\SheetMusic.Api.Test --filter "FullyQualifiedName~PartSearchTests|FullyQualifiedName~PartAliasTests"
```

- Every `dotnet test` needs a `--filter` naming those classes or methods. A hook (`.github/hooks/`) denies the command otherwise. Don't work around it, for example with a filter broad enough to match everything.
- This also applies to review fixes, merges, rebases, conflict resolution and the final check before a commit or pull request. After resolving conflicts, test only what the conflicted code affects.
- Don't rerun tests that already passed unless code they cover has changed since. Reviewers rely on the reported results.
- When delegating, never ask for "the full suite" or "all tests to pass". Name the test classes to run, or ask for the tests covering the change.
- Report which tests you ran, and leave the rest to CI.
