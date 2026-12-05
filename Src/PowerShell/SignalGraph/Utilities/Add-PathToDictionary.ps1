function Add-PathToDictionary {
    param (
        $Dictionary,
        [Parameter(Mandatory)] [string]$Path,
        [Parameter()] $Value,
        [string] $AddStyle
    )

    $opSignal = [Signal]::Start("Add-PathToDictionary", $Dictionary) | Select-Object -Last 1

    $symbolMap = @{
        "%" = "Jacket"
        "*" = "Pointer"
        "!" = "ReversePointer"
        "@" = "Result"
        "$" = "Signal"
        "#" = "Grid"
    }

    function Split-WritePath {
        param ([string]$Text)

        # Finish validation before the caller can create any containers.
        $parts = [System.Collections.Generic.List[object]]::new()
        $position = 0
        while ($position -lt $Text.Length) {
            $quoted = $Text[$position] -eq '"' -or $Text[$position] -eq "'"
            $buffer = [System.Text.StringBuilder]::new()
            if ($quoted) {
                $delimiter = $Text[$position++]
                $closed = $false
                while ($position -lt $Text.Length) {
                    $character = $Text[$position++]
                    if ($character -eq $delimiter) {
                        if ($position -lt $Text.Length -and $Text[$position] -eq $delimiter) {
                            $null = $buffer.Append($delimiter)
                            $position++
                        } else {
                            $closed = $true
                            break
                        }
                    } else {
                        $null = $buffer.Append($character)
                    }
                }
                if (-not $closed) { throw 'Unclosed quoted path segment.' }
                if ($position -lt $Text.Length -and $Text[$position] -ne '.') {
                    throw 'A quoted path segment must end at a period or the end of the path.'
                }
            } else {
                # Preserve existing unquoted keys such as O'Brien. Quotes only
                # delimit a literal when they start the segment.
                while ($position -lt $Text.Length -and $Text[$position] -ne '.') {
                    $null = $buffer.Append($Text[$position++])
                }
            }
            $key = $buffer.ToString()
            if ($key.Length -eq 0 -or (-not $quoted -and [string]::IsNullOrWhiteSpace($key))) {
                throw 'Empty path segment.'
            }
            if (-not $quoted -and $symbolMap.ContainsKey($key)) { $key = $symbolMap[$key] }
            $parts.Add([pscustomobject]@{ Key = $key; Quoted = $quoted })
            if ($position -lt $Text.Length) {
                $position++
                if ($position -eq $Text.Length) { throw 'Empty path segment.' }
            }
        }
        if ($parts.Count -eq 0) { throw 'Empty path.' }
        return $parts.ToArray()
    }

    function Update-ContextFromSegment {
        param (
            [object]$CurrentContext,
            [string]$Key
        )

        switch ($Key) {
            "Signal" { return $CurrentContext }
            #"Pointer" { return "Pointer" }
            "Grid" { return $CurrentContext }
            #"Result" { return "Result" }
            #"Jacket" { return "Jacket" }
            default { return $CurrentContext }
        }
    }

    try {
        $segments = @(Split-WritePath -Text $Path)
        $currentContext = $null

        if ($segments.Count -lt 1) {
            $opSignal.LogCritical("Path too short or empty.")
            return $opSignal
        }

        $current = $Dictionary
        $segments = @($segments) 

        for ($i = 0; $i -lt $segments.Count; $i++) {
            $key = $segments[$i].Key
            $isLiteral = $segments[$i].Quoted

            $currentContext = Update-ContextFromSegment -CurrentContext $currentContext -Key $key
            $isFinal = ($i -eq $segments.Count - 1)

            if ($null -eq $current) {
                $opSignal.LogCritical("Null encountered at segment '$key'")
                return $opSignal
            }

            # Auto-unwrap Signal/Graph
            #if ($current -is [Signal]) { $current = $current.GetResult() }
            #if ($current -is [Graph])  { $current = $current.Grid }

            $processed = $false

            # ░▒▓█ SYMBOLIC STRUCTURE STEPS █▓▒░
            if (-not $isLiteral) { switch ($key) {
                "Jacket" {
                    #             $currentContext = $null #Reset CurrentContext once we exit the Graph
                    if ($current -is [Signal]) {
                        $current = $current.GetJacket()
                        $processed = $true
                        continue
                    }
                    else {
                        $opSignal.LogCritical("'Jacket' expected Signal, got $($current.GetType().Name)")
                        return $opSignal
                    }
                }
                "Pointer" {
                    if ($current -is [Signal]) {
                        if (-not $current.Pointer) {
                            $current.SetPointer(([Graph]::Start("AutoCreated", $current, $true) | select-Object -Last 1).GetResult())
                        }
                        $current = $current.GetPointer()
                        $currentContext = $current
                        $processed = $true
                        continue
                    }
                    else {
                        $opSignal.LogCritical("'Pointer' expected Signal, got $($current.GetType().Name)")
                        return $opSignal
                    }
                }
                "Result" {
                    $currentContext = $null #Reset CurrentContext once we exit the Pointer/Graph
                    if ($current -is [Signal]) {
                        if ($isFinal) {
                            $current.SetResult($Value)
                            #                            $opSignal.LogInformation("📥 Wrote '$key' → $($Value.GetType().Name)")
                        }
                        else {
                            if (-not $current.HasResult()) {
                                $current.SetResult([ordered]@{})
                            }
                            $current = $current.GetResult()
                        }

                        $processed = $true
                        continue
                    }
                    elseif ($current -is [Graph]) {
                        if (-not $current.Grid) {
                            $current.Grid = [Signal]::Start("AutoCreated")
                        }
                        $current = $current.Grid
                        $processed = $true
                        continue
                    }
                    else {
                        $opSignal.LogCritical("'Result' segment unsupported on $($current.GetType().Name)")
                        return $opSignal
                    }
                }
                "Grid" {
                    #              $currentContext = $null #Reset CurrentContext once we exit the Graph
                    if ($current -is [Graph]) {
                        if (-not $current.Grid) {
                            $current.Grid = [ordered]@{}
                        }
                        $current = $current.Grid
                        $processed = $true
                        continue
                    }
                    else {
                        #$graph = [Graph]::Start("AutoCreated")
                        $current.SetPointer(([Graph]::Start("AutoCreated", $current, $true) | select-Object -Last 1).GetResult())
                        $current = $current.GetPointer()
                        <#
                        if ($current -is [System.Collections.IDictionary]) {
                            $current["Grid"] = $graph.Grid
                            $current = $graph.Grid
                            continue
                        }
                        else {
                            $opSignal.LogCritical("'Grid' requires Graph or dictionary host.")
                            return $opSignal
                        }
                        #>
                    }
                }
                "Signal" {
                    #             $currentContext = $null #Reset CurrentContext once we exit the Graph
                    if ($current -is [System.Collections.IDictionary]) {
                        if (-not $current.Contains("Signal")) {
                            $current["Signal"] = [Signal]::Start("AutoCreated")
                        }
                        $current = $current["Signal"]
                        $processed = $true
                        continue
                    }
                    else {
                        $opSignal.LogCritical("'Signal' key requires dictionary host.")
                        return $opSignal
                    }
                }
            }

            }

            if ($processed) {
                continue
            }

            # ░▒▓█ FINAL WRITE █▓▒░
            if ($isFinal) {
                if ($currentContext -is [Graph]) {
                    if ($Value -is [Signal]) {
                        $currentContext.RegisterSignal($key, $Value)
                    }
                    else {
                        $currentContext.RegisterResultAsSignal($key, $Value)
                    }

                    $processed = $true
                }
                elseif ($current -is [System.Collections.IDictionary]) {
                    $current[$key] = $Value
                }
                elseif ($current -is [System.Object[]]) {
                    $current[$key] = $Value
                }
                elseif ($current -is [PSCustomObject] -or $current -is [System.Management.Automation.PSObject]) {
                    if (-not $current.PSObject.Properties[$key]) {
                        Add-Member -InputObject $current -MemberType NoteProperty -Name $key -Value $Value
                    }
                    else {
                        if ($AddStyle -eq "Append" -and $Value -is [PSCustomObject]) {
                            # When AddStyle is Append and $Value is a PSCustomObject,
                            # append each property from $Value onto the existing object/dictionary at $current.$key.

                            $appendToProperty = $current.PSObject.Properties[$key]

                            if ($null -eq $appendToProperty) {
                                throw "Cannot append because key '$key' does not exist on current object."
                            }

                            $appendToDictionary = $appendToProperty.Value

                            # This got expanded to support Dictionary or PSCustomObject. When a new thing is added, it's added as a Dictionary, but when it's converted from Json, it gets created as PSCustomObject
                            # instead of having to support both types of objects, the create above could create a PSCustomObject and then we wouldn't need to differentiate with the if ($appendToDictionary -is [System.Collections.IDictionary]) { block 
                            foreach ($valueProperty in $Value.PSObject.Properties) {
                                $valueKey = $valueProperty.Name
                                $valueValue = $valueProperty.Value

                                if ($appendToDictionary -is [System.Collections.IDictionary]) {
                                    # Works for hashtable and OrderedDictionary
                                    if (-not $appendToDictionary.Contains($valueKey)) {
                                        $appendToDictionary.Add($valueKey, $valueValue)
                                    }
                                    else {
                                        $appendToDictionary[$valueKey] = $valueValue
                                    }
                                }
                                elseif ($appendToDictionary -is [PSCustomObject]) {
                                    # Works for PSCustomObject
                                    if (-not $appendToDictionary.PSObject.Properties[$valueKey]) {
                                        Add-Member `
                                            -InputObject $appendToDictionary `
                                            -MemberType NoteProperty `
                                            -Name $valueKey `
                                            -Value $valueValue
                                    }
                                    else {
                                        $appendToDictionary.$valueKey = $valueValue
                                    }
                                }
                                else {
                                    throw "Cannot append property '$valueKey' because target '$key' is type '$($appendToDictionary.GetType().FullName)', not PSCustomObject or IDictionary."
                                }
                            }
                        }
                        else {
                            $current.$key = $Value
                        }                    
                    }
                }
                elseif ($current.GetType().IsClass -and $current.GetType().Namespace -ne "System") {
                    $prop = $current.GetType().GetProperty($key)
                    if ($null -eq $prop -or -not $prop.CanWrite) {
                        $opSignal.LogCritical("Cannot write '$key' on class '$($current.GetType().Name)'")
                        return $opSignal
                    }
                    $prop.SetValue($current, $Value)
                }
                elseif ($current -is [System.Object[]]) {
                    $current[$key] = $Value
                }
                else {
                    $opSignal.LogCritical("Unsupported type at final write: $($current.GetType().FullName)")
                    return $opSignal
                }

                $valueType = if ($null -eq $Value) { 'null' } else { $Value.GetType().Name }
                $opSignal.LogInformation("📥 Wrote '$key' → $valueType")
                $opSignal.SetResult($Dictionary)
                return $opSignal
            }

            if ($processed) {
                continue
            }

            # ░▒▓█ INTERMEDIATE OBJECTS █▓▒░
            if ($current -is [System.Collections.IDictionary]) {
                #    if (-not $current.Contains($key)) {

                if ($currentContext -is [Graph]) {
                    # ░▒▓█ GRAPH CONTEXT → LOOKUP OR REGISTER SOVEREIGN SIGNAL █▓▒░
                    $grid = $currentContext.Grid

                    if ($grid.Contains($key) -and $grid[$key] -is [Signal]) {
                        $current = $grid[$key]
                    }
                    else {
                        $newSignal = [Signal]::Start($key)
                        $currentContext.RegisterSignal($key, $newSignal)
                        $current = $newSignal
                    }
                }
                else {
                    # ░▒▓█ GENERIC DICTIONARY █▓▒░
                    if (-not $current.Contains($key)) {
                        $current[$key] = [ordered]@{}
                    }

                    $current = $current[$key]
                }
                #
                #    } else {
                #        $current = $current[$key]
                #    }
            }
            elseif ($current -is [PSCustomObject] -or $current -is [System.Management.Automation.PSObject]) {
                if (-not $current.PSObject.Properties[$key]) {
                    try {   
                        Add-Member -InputObject $current -MemberType NoteProperty -Name $key -Value ([ordered]@{})                        
                    }
                    catch {
                        $opSignal.LogCritical("Exception adding member '$key': $_", $null, $_)
                        return $opSignal
                    }
                }
                $current = $current.$key
            }
            elseif ($current.GetType().IsClass -and $current.GetType().Namespace -ne "System") {
                $prop = $current.GetType().GetProperty($key)
                if ($null -eq $prop) {
                    $opSignal.LogCritical("Class '$($current.GetType().Name)' missing property '$key'")
                    return $opSignal
                }
                $next = $prop.GetValue($current)
                if ($null -eq $next) {
                    $next = New-Object -TypeName $prop.PropertyType
                    $prop.SetValue($current, $next)
                }
                $current = $next
            }

            # ░▒▓█ ARRAY NAME SELECTOR (NON-NUMERIC) █▓▒░
            # Navigate into an array by selecting an element with .Name == $key.
            # Does NOT create/append. If missing, caller should append separately.
            elseif (($current -is [System.Collections.IEnumerable]) -and -not ($current -is [string]) -and ($key -notmatch '^\d+$')) {
                $match = $null

                # Determine selector property + value
                $propertyName = 'Name'
                $propertyValue = $key

                if (-not $isLiteral -and $key -match '^(?<prop>[^=]+)=(?<val>.+)$') {
                    $propertyName = $matches['prop']
                    $propertyValue = $matches['val']
                }

                foreach ($item in $current) {
                    if ($null -eq $item) { continue }

                    $prop = $item.PSObject.Properties[$propertyName]
                    if ($null -ne $prop -and "$($prop.Value)" -eq $propertyValue) {
                        $match = $item
                        break
                    }
                }

                if ($null -eq $match) {
                    $opSignal.LogCritical(
                        "Array navigation failed: no element with $propertyName='$propertyValue' found. Append the object to the array in a separate step, then retry path navigation."
                    )
                    return $opSignal
                }

                $current = $match
                continue
            }

            else {
                $opSignal.LogCritical("Unsupported type at '$key': $($current.GetType().FullName)")
                return $opSignal
            }
        }
    }
    catch {
        $opSignal.LogCritical("Exception during Add-PathToDictionary: $($_.Exception.Message)", $null, $_)
        return $opSignal
    }

    return $opSignal
}
