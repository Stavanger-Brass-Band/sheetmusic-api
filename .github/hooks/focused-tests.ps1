# preToolUse hook: denies agent shell commands that run `dotnet test` without --filter.
# A preToolUse hook that fails blocks every tool call, so any unexpected input is allowed.
try {
    $payload = [Console]::In.ReadToEnd() | ConvertFrom-Json
    $toolArgs = $payload.toolArgs
    if ($toolArgs -is [string]) { $toolArgs = $toolArgs | ConvertFrom-Json }

    # Join continued lines so a --filter on the next line is seen.
    $command = [string]$toolArgs.command -replace '[`\\]\r?\n', ' '

    # `dotnet test` in command position (not quoted in a search or commit message), up to the next separator.
    $pattern = '(?m)(?:^|[;&|({=])\s*dotnet(?:\.exe)?\s+test\b(?<args>(?:"[^"]*"|''[^'']*''|>&|[^;&|\r\n"''])*)'

    foreach ($run in [regex]::Matches($command, $pattern)) {
        if ($run.Groups['args'].Value -notmatch '(^|\s)(--filter(-\w+)?|--list-tests|--help|-h)(?=[\s:=]|$)') {
            @{
                permissionDecision       = 'deny'
                permissionDecisionReason = 'Full test runs are not allowed locally; CI runs the suite on the pull request (see AGENTS.md). Rerun with --filter naming only the test classes or methods that cover your change. Do not use a filter that matches everything.'
            } | ConvertTo-Json -Compress
            break
        }
    }
}
catch { }
exit 0
