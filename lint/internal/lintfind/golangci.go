package lintfind

import (
	"encoding/json"
	"io"

	"github.com/tvrmsmith/coding-standards/internal/srcpath"
)

// golangciReport is the subset of golangci-lint's own JSON output this parser
// reads. Report is golangci's own bookkeeping and is never read: go.sh
// already reads golangci's exit code to tell a broken run from a clean one,
// so nothing here needs to second-guess that.
type golangciReport struct {
	Issues []golangciIssue `json:"Issues"`
}

type golangciIssue struct {
	FromLinter string             `json:"FromLinter"`
	Text       string             `json:"Text"`
	Severity   string             `json:"Severity"`
	Pos        golangciPos        `json:"Pos"`
	End        *golangciEnd       `json:"End"`
	LineRange  *golangciLineRange `json:"LineRange"`
}

type golangciPos struct {
	Filename string `json:"Filename"`
	Line     int    `json:"Line"`
	Column   int    `json:"Column"`
}

// golangciEnd is where an analyzer said its finding ends, read for Line
// alone. Stock golangci-lint never writes it: go/build.sh patches the binary
// with go/patches/golangci-end-position.patch so that it carries
// analysis.Diagnostic.End.
type golangciEnd struct {
	Line int `json:"Line"`
}

// golangciLineRange is read for To alone. From repeats Pos.Line on every
// issue golangci attaches a range to, and a span starts where its issue is
// reported.
type golangciLineRange struct {
	To int `json:"To"`
}

// ParseGolangCI reads golangci-lint's own JSON report and returns every issue
// it can place inside root, alongside the issues it dropped as unplaceable.
func ParseGolangCI(r io.Reader, root srcpath.Root) ([]Finding, []Dropped, error) {
	var report golangciReport
	if err := json.NewDecoder(r).Decode(&report); err != nil {
		return nil, nil, UnreadableReportError{Format: "golangci", Message: "malformed JSON: " + err.Error()}
	}

	var findings []Finding
	var dropped []Dropped
	for _, issue := range report.Issues {
		finding, drop, ok := placeGolangCIIssue(issue, root)
		if !ok {
			dropped = append(dropped, drop)
			continue
		}
		findings = append(findings, finding)
	}
	for i := range findings {
		findings[i].Language = LanguageGo
	}
	return findings, dropped, nil
}

// placeGolangCIIssue turns one golangci issue into a Finding, or says how it
// was dropped when Pos.Filename does not resolve inside root.
func placeGolangCIIssue(issue golangciIssue, root srcpath.Root) (Finding, Dropped, bool) {
	if issue.Pos.Filename == "" {
		return unparsed("golangci", "issue carries no filename", issue.Text), Dropped{}, true
	}

	path, ok := root.Place(issue.Pos.Filename).Inside()
	if !ok {
		return Finding{}, Dropped{Rule: issue.FromLinter, URI: issue.Pos.Filename, Outside: true}, false
	}

	if issue.Pos.Line == 0 {
		return unparsed("golangci", "issue carries no usable line", issue.Text,
			Location{Path: path, StartLine: 1, StartColumn: 1, EndLine: 1}), Dropped{}, true
	}
	if issue.FromLinter == "" {
		return unparsed("golangci", "issue carries no linter", issue.Text, golangciLocation(issue, path)), Dropped{}, true
	}

	severity := issue.Severity
	if severity == "" {
		severity = "warning"
	}

	return Finding{
		Rule:         issue.FromLinter,
		Message:      issue.Text,
		Severity:     severity,
		IgnoresScope: ignoresGolangCIScope(issue.FromLinter),
		Locations:    []Location{golangciLocation(issue, path)},
	}, Dropped{}, true
}

// ignoresGolangCIScope reports whether linter names an analysis that never
// actually ran rather than a defect at a location. golangci reports a
// package that fails to compile as a single "typecheck" issue at Pos.Line 1,
// Pos.Column 0, so a clean scope result under it proves nothing: the package
// was never checked. This is the same reasoning the SARIF parser applies to
// AD0001, CS8032, CS8034 and CS9057.
func ignoresGolangCIScope(linter string) bool {
	return linter == "typecheck"
}

// golangciLocation reads one issue's Pos, End and LineRange into a Location.
// EndLine is the furthest of End.Line, LineRange.To and Pos.Line, and
// StartColumn falls back to 1 when golangci writes 0, which the typecheck
// linter genuinely does.
//
// End comes from analyzers, the two custom ones under go/plugin among them,
// and only from the patched binary go/build.sh makes. LineRange comes from the
// few linters that set it themselves (dupl, gosec, revive). Each is read
// wherever it is present, so a stock binary still parses, scoping each
// finding by its first line as it always did.
//
// An end below Pos.Line is refused, since the scope filter wants
// line >= StartLine && line <= EndLine and such a span matches no line at
// all, so the finding would vanish with neither a Dropped entry nor an
// UNPARSED marker. Every sibling parser defends its span the same way.
func golangciLocation(issue golangciIssue, path srcpath.Path) Location {
	endLine := issue.Pos.Line
	if issue.End != nil && issue.End.Line > endLine {
		endLine = issue.End.Line
	}
	if issue.LineRange != nil && issue.LineRange.To > endLine {
		endLine = issue.LineRange.To
	}
	startColumn := issue.Pos.Column
	if startColumn == 0 {
		startColumn = 1
	}
	return Location{Path: path, StartLine: issue.Pos.Line, StartColumn: startColumn, EndLine: endLine}
}
