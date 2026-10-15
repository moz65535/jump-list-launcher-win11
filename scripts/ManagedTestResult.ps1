function Get-ManagedTestVerdict {
    param(
        [Parameter(Mandatory = $true)][string]$ResultPath,
        [Parameter(Mandatory = $true)][int]$RunnerExitCode
    )

    $verdict = [pscustomobject]@{
        Pass = $false
        Reason = 'ResultInvalid'
        Detail = ''
        Executed = $null
        Passed = $null
        Failed = $null
        RunnerExitCode = $RunnerExitCode
        ResultPath = $ResultPath
    }
    try {
        if (!(Test-Path -LiteralPath $ResultPath -PathType Leaf)) {
            $verdict.Reason = 'TrxMissing'
            throw 'The current execution did not produce its TRX file.'
        }
        # Prohibit DTDs and external entities; malformed/empty XML must fail closed.
        $settings = New-Object System.Xml.XmlReaderSettings
        $settings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
        $settings.XmlResolver = $null
        $reader = [System.Xml.XmlReader]::Create($ResultPath, $settings)
        try {
            $xml = New-Object System.Xml.XmlDocument
            $xml.XmlResolver = $null
            $xml.Load($reader)
        }
        finally { $reader.Dispose() }
        $ns = New-Object System.Xml.XmlNamespaceManager($xml.NameTable)
        $ns.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
        $runs = $xml.SelectNodes('/t:TestRun', $ns)
        $summaries = $xml.SelectNodes('/t:TestRun/t:ResultSummary', $ns)
        $counters = $xml.SelectNodes('/t:TestRun/t:ResultSummary/t:Counters', $ns)
        $results = $xml.SelectNodes('/t:TestRun/t:Results', $ns)
        if ($runs.Count -ne 1 -or $summaries.Count -ne 1 -or $counters.Count -ne 1 -or $results.Count -ne 1) {
            throw 'Required TRX TestRun, ResultSummary, Counters or Results structure is missing or duplicated.'
        }
        $required = @('total', 'executed', 'passed', 'failed', 'error', 'timeout', 'aborted',
            'inconclusive', 'passedButRunAborted', 'notRunnable', 'notExecuted', 'disconnected', 'inProgress', 'pending')
        $values = @{}
        foreach ($attribute in $counters[0].Attributes) {
            [long]$number = 0
            if ($attribute.Value -notmatch '^[0-9]+$' -or
                ![long]::TryParse($attribute.Value, [ref]$number)) {
                throw "Invalid counter: $($attribute.Name)."
            }
            $values[$attribute.Name] = $number
        }
        foreach ($name in $required) {
            if (!$values.ContainsKey($name)) { throw "Missing counter: $name." }
        }
        $verdict.Executed = $values.executed
        $verdict.Passed = $values.passed
        $verdict.Failed = $values.failed
        $entries = $xml.SelectNodes('/t:TestRun/t:Results/t:UnitTestResult', $ns)
        $outcomes = @{ Passed = 0L; Failed = 0L; NotExecuted = 0L }
        foreach ($entry in $entries) {
            $outcome = $entry.GetAttribute('outcome')
            if (!$outcomes.ContainsKey($outcome)) { throw "Non-success result outcome: $outcome." }
            $outcomes[$outcome]++
        }
        # Successful VSTest runs may contain skipped results, but must execute at least one test.
        if ($values.total -ne $entries.Count -or $values.total -lt $values.executed -or
            $values.executed -ne ($values.passed + $values.failed) -or
            $values.total -ne ($values.executed + $values.notExecuted) -or
            $values.passed -ne $outcomes.Passed -or $values.failed -ne $outcomes.Failed -or
            $values.notExecuted -ne $outcomes.NotExecuted) {
            throw 'Counters contradict each other or the individual TRX results.'
        }
        foreach ($name in @('error', 'timeout', 'aborted', 'inconclusive', 'passedButRunAborted',
                'notRunnable', 'disconnected', 'inProgress', 'pending')) {
            if ($values[$name] -ne 0) { throw "Non-success counter: $name=$($values[$name])." }
        }
        if ($summaries[0].GetAttribute('outcome') -ne 'Completed') {
            throw 'The TRX run did not complete normally.'
        }
        if ($values.executed -eq 0) {
            $verdict.Reason = 'ZeroExecuted'
            throw 'Zero tests executed (including an all-skipped run).'
        }
        if ($values.failed -ne 0) {
            $verdict.Reason = 'TestsFailed'
            throw 'One or more tests failed.'
        }
        $verdict.Pass = $true
        $verdict.Reason = 'Pass'
    }
    catch {
        $verdict.Detail = $_.Exception.Message
    }
    # Parsing success cannot replace a nonzero native runner exit code.
    if ($RunnerExitCode -ne 0) {
        $verdict.Detail = "Runner exit code $RunnerExitCode. Result: $($verdict.Reason). $($verdict.Detail)"
        $verdict.Pass = $false
        $verdict.Reason = 'RunnerFailed'
    }
    return $verdict
}
