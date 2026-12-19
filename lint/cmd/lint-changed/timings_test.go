package main

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
)

func TestParseESLintStatsSumsRulesOverFilesAndPasses(t *testing.T) {
	body := `[
	 {"filePath":"a.ts","messages":[],"stats":{"times":{"passes":[
	   {"parse":{"total":2.5},"rules":{"no-var":{"total":1.25},"eqeqeq":{"total":0.5}},"fix":{"total":0},"total":5}
	 ]},"fixPasses":0}},
	 {"filePath":"b.ts","messages":[],"stats":{"times":{"passes":[
	   {"parse":{"total":1.5},"rules":{"no-var":{"total":0.75}},"fix":{"total":0},"total":3}
	 ]},"fixPasses":0}},
	 {"filePath":"c.ts","messages":[]}
	]`
	var b timingBreakdown
	if err := parseESLintStats([]byte(body), &b); err != nil {
		t.Fatal(err)
	}
	want := map[string]int64{"(parse)": 4000, "no-var": 2000, "eqeqeq": 500}
	assertSums(t, b.sums, want)
}

func TestParseESLintStatsEmptyReportIsNoTimes(t *testing.T) {
	var b timingBreakdown
	if err := parseESLintStats(nil, &b); err != nil {
		t.Fatal(err)
	}
	if len(b.sums) != 0 {
		t.Fatalf("sums = %v, want none", b.sums)
	}
}

// A golangci-lint v2.16.0 -v log, trimmed to the lines the parser reads and
// one it must not.
const golangciLog = `level=info msg="golangci-lint has version 2.16.0 built with go1.26.0"
level=info msg="[loader] Go packages loading at mode 8767 (name|types_sizes|compiled_files|deps|exports_file|files|imports) took 486.464587ms"
level=info msg="[linters_context/goanalysis] analyzers took 2.057680093s with top 10 stages: buildir: 1.082140632s, nilness: 133.739445ms, printf: 133.621064ms, gocritic: 850µs"
level=info msg="[runner] linters took 1.40s with stages: goanalysis_metalinter: 1.38s"
level=warning msg="[config_reader] a deprecated option"
`

func TestParseGolangciStagesReadsStagesAndLoading(t *testing.T) {
	var b timingBreakdown
	parseGolangciStages([]byte(golangciLog+golangciLog), &b)
	want := map[string]int64{
		"(load packages)": 2 * 486464,
		"buildir":         2 * 1082140,
		"nilness":         2 * 133739,
		"printf":          2 * 133621,
		"gocritic":        2 * 850,
	}
	assertSums(t, b.sums, want)
}

func TestParseGolangciStagesCacheHitHasNoStages(t *testing.T) {
	var b timingBreakdown
	parseGolangciStages([]byte(`level=info msg="[linters_context/goanalysis] analyzers took 0s with no stages"`+"\n"), &b)
	if len(b.sums) != 0 {
		t.Fatalf("sums = %v, want none", b.sums)
	}
}

// An MSBuild detailed log with ReportAnalyzer, as SDK 10.0.116 writes it:
// assembly rows, analyzer rows, a "<0.001" row and the generator table after.
const msbuildLog = `  Some other line
         NOTE: Elapsed time may be less than analyzer execution time because analyzers can run concurrently.
         Total analyzer execution time: 0.019 seconds.
         Time (s)    %   Analyzer
         0.015   78   Microsoft.CodeAnalysis.NetAnalyzers, Version=10.0.116.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35
         0.005   26      Microsoft.CodeQuality.Analyzers.ApiDesignGuidelines.TypeNamesShouldNotMatchNamespacesAnalyzer (CA1724)
         <0.001    3      Microsoft.NetCore.Analyzers.Runtime.DoNotPassLiteralsAsLocalizedParameters (CA1303)
         0.002   10      Tvrmsmith.Analyzers.NoCommentsAnalyzer (TVRM0008)
         Total generator execution time: 0.002 seconds.
         Time (s)    %   Generator
         0.001   42   Microsoft.Interop.ComInterfaceGenerator, Version=10.0.15.7010, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a
         0.001   23      Microsoft.Interop.ComInterfaceGenerator
`

func TestParseMSBuildAnalyzersSkipsAssembliesAndGenerators(t *testing.T) {
	var b timingBreakdown
	parseMSBuildAnalyzers([]byte(msbuildLog+msbuildLog), &b)
	want := map[string]int64{
		"TypeNamesShouldNotMatchNamespacesAnalyzer (CA1724)": 10000,
		"DoNotPassLiteralsAsLocalizedParameters (CA1303)":    0,
		"NoCommentsAnalyzer (TVRM0008)":                      4000,
	}
	assertSums(t, b.sums, want)
}

// bun lint --timing's block from a Bun 1.5.0 run over ten files through the
// harness layer, after the summary line bun-lint.sh keeps out of it.
const bunTimingBlock = `  wall: 1.4ms finding files and configs, 0.2ms type checking and linting, 801.5ms linting without types, 0.7ms formatting, 2845.8ms total, 4 threads
  all threads: 0.2ms reading, 1.2ms parsing and binding, 765.6ms in rules
  JavaScript: 1 engines loaded 896 modules, 15.8 MB of source, in 141.7ms; peak 143 MB
  fast parser: 10 files
  linted without the name filter: 0 files
  linted with types: 0 files
`

func TestParseBunTimingSumsPhasesOverRuns(t *testing.T) {
	var b timingBreakdown
	parseBunTiming([]byte(bunTimingBlock+bunTimingBlock), &b)
	want := map[string]int64{
		"finding files and configs":     2 * 1400,
		"type checking and linting":     2 * 200,
		"linting without types":         2 * 801500,
		"formatting":                    2 * 700,
		"(not in a named phase)":        2 * (2845800 - 1400 - 200 - 801500 - 700),
		"reading (threads)":             2 * 200,
		"parsing and binding (threads)": 2 * 1200,
		"in rules (threads)":            2 * 765600,
		"(loading JavaScript plugins)":  2 * 141700,
	}
	assertSums(t, b.sums, want)
}

func TestParseBunTimingSkipsZeroPhasesAndOtherLines(t *testing.T) {
	var b timingBreakdown
	parseBunTiming([]byte("Linted 1 file [2.23ms]\n  wall: 0.3ms finding files and configs, 0.0ms formatting, 0.3ms total, 4 threads\n  JavaScript: 0 engines loaded 0 modules, 0.0 MB of source, in 0.0ms\n"), &b)
	assertSums(t, b.sums, map[string]int64{"finding files and configs": 300})
}

func TestBuildTraceIsChromeTraceEventFormat(t *testing.T) {
	steps := []timingStep{
		{Lang: "ts", Name: "ts", Start: 1_000_000, End: 1_400_000},
		{Lang: "ts", Name: "ts packages/a", Start: 1_010_000, End: 1_390_000},
		{Lang: "filter", Name: "filter", Start: 1_400_000, End: 1_450_000},
	}
	b := &timingBreakdown{Lang: "ts", Unit: "rules"}
	b.add("no-var", 3000)
	b.add("(parse)", 9000)
	body, err := buildTrace(steps, map[string]*timingBreakdown{"ts": b}, map[string]any{"mode": "staged"})
	if err != nil {
		t.Fatal(err)
	}
	var trace struct {
		TraceEvents []struct {
			Name string         `json:"name"`
			Ph   string         `json:"ph"`
			TS   int64          `json:"ts"`
			Dur  *int64         `json:"dur"`
			PID  int            `json:"pid"`
			TID  int            `json:"tid"`
			Args map[string]any `json:"args"`
		} `json:"traceEvents"`
		DisplayTimeUnit string         `json:"displayTimeUnit"`
		OtherData       map[string]any `json:"otherData"`
	}
	if err := json.Unmarshal(body, &trace); err != nil {
		t.Fatal(err)
	}
	if trace.DisplayTimeUnit != "ms" || trace.OtherData["mode"] != "staged" {
		t.Fatalf("displayTimeUnit %q, otherData %v", trace.DisplayTimeUnit, trace.OtherData)
	}
	var got []string
	for _, e := range trace.TraceEvents {
		if e.PID != 1 {
			t.Fatalf("event %q has pid %d", e.Name, e.PID)
		}
		switch e.Ph {
		case "M":
			got = append(got, "M "+e.Name)
		case "X":
			if e.Dur == nil {
				t.Fatalf("complete event %q has no dur", e.Name)
			}
			got = append(got, strings.Join([]string{"X", e.Name, strconv.Itoa(e.TID), strconv.Itoa(int(e.TS)), strconv.Itoa(int(*e.Dur))}, " "))
		default:
			t.Fatalf("unexpected phase %q", e.Ph)
		}
	}
	want := []string{
		"M process_name", "M thread_name", "M thread_sort_index",
		"X ts 1 0 400000",
		"X ts packages/a 1 10000 380000",
		"X filter 1 400000 50000",
		"M thread_name", "M thread_sort_index",
		"X (parse) 2 0 9000",
		"X no-var 2 9000 3000",
	}
	if strings.Join(got, "\n") != strings.Join(want, "\n") {
		t.Fatalf("events:\n%s\nwant:\n%s", strings.Join(got, "\n"), strings.Join(want, "\n"))
	}
}

func TestRunTimingsWritesTraceAndHistory(t *testing.T) {
	pinGitEnv(t)
	state := t.TempDir()
	t.Setenv("XDG_STATE_HOME", state)
	dir := t.TempDir()
	report := filepath.Join(dir, "1.json")
	writeFile(t, report, `[{"stats":{"times":{"passes":[{"parse":{"total":1},"rules":{"no-var":{"total":2}}}]}}}]`)
	writeFile(t, filepath.Join(dir, "steps.tsv"), "ts\tts\t100\t2100\nfilter\tfilter\t2100\t2600\n")
	writeFile(t, filepath.Join(dir, "sources.tsv"), "eslint\tts\tpkg\t"+report+"\nnote\tgo\tm\tno breakdown here\n")

	for run := range 2 {
		var stderr bytes.Buffer
		if code := runTimings(TimingsArgs{Dir: dir, Mode: "staged", Status: 0}, nil, &stderr); code != 0 {
			t.Fatalf("run %d: exit %d, stderr:\n%s", run, code, stderr.String())
		}
		out := stderr.String()
		for _, want := range []string{"ts             2ms", "total          2ms", "ts: slowest 2 of 2 rules", "2ms  no-var", "ui.perfetto.dev"} {
			if !strings.Contains(out, want) {
				t.Fatalf("run %d: stderr lacks %q:\n%s", run, want, out)
			}
		}
	}

	traces, err := filepath.Glob(filepath.Join(state, "coding-standards", "timings", "*.json"))
	if err != nil || len(traces) != 2 {
		t.Fatalf("traces = %v, %v; want two, one per run", traces, err)
	}
	history, err := os.ReadFile(filepath.Join(state, "coding-standards", "timings.jsonl")) //nolint:gosec // G304: the test's own temp state directory
	if err != nil {
		t.Fatal(err)
	}
	lines := strings.Split(strings.TrimSpace(string(history)), "\n")
	if len(lines) != 2 {
		t.Fatalf("history has %d lines, want 2", len(lines))
	}
	var line timingsHistoryLine
	if err := json.Unmarshal([]byte(lines[0]), &line); err != nil {
		t.Fatal(err)
	}
	if line.TotalMS != 2.5 || line.StepsMS["ts"] != 2 || line.Top["ts"][0].Name != "no-var" || line.Mode != "staged" {
		t.Fatalf("history line = %+v", line)
	}
}

func TestRunTimingsKeepsBunPhasesApartFromESLintRules(t *testing.T) {
	pinGitEnv(t)
	state := t.TempDir()
	t.Setenv("XDG_STATE_HOME", state)
	dir := t.TempDir()
	report := filepath.Join(dir, "1.json")
	writeFile(t, report, `[{"stats":{"times":{"passes":[{"parse":{"total":1},"rules":{"no-var":{"total":2}}}]}}}]`)
	phases := filepath.Join(dir, "2.timing")
	writeFile(t, phases, bunTimingBlock)
	writeFile(t, filepath.Join(dir, "steps.tsv"), "ts\tts\t100\t3000100\n")
	writeFile(t, filepath.Join(dir, "sources.tsv"), "bun\tts\tpkg-b\t"+phases+"\neslint\tts\tpkg-a\t"+report+"\n")

	var stderr bytes.Buffer
	if code := runTimings(TimingsArgs{Dir: dir, Mode: "staged"}, nil, &stderr); code != 0 {
		t.Fatalf("exit %d, stderr:\n%s", code, stderr.String())
	}
	out := stderr.String()
	rules := strings.Index(out, "ts: slowest 2 of 2 rules")
	bun := strings.Index(out, "ts: slowest 9 of 9 bun lint phases")
	if rules < 0 || bun < rules {
		t.Fatalf("want the rules table, then the bun phases table:\n%s", out)
	}
	if !strings.Contains(out[bun:], "2.04s  (not in a named phase)") || strings.Contains(out[bun:], "no-var") {
		t.Fatalf("bun table mixed up:\n%s", out[bun:])
	}

	history, err := os.ReadFile(filepath.Join(state, "coding-standards", "timings.jsonl")) //nolint:gosec // G304: the test's own temp state directory
	if err != nil {
		t.Fatal(err)
	}
	var line timingsHistoryLine
	if err := json.Unmarshal(history, &line); err != nil {
		t.Fatal(err)
	}
	if line.Top["ts"][0].Name != "no-var" || line.Top["ts/bun"][0].Name != "(not in a named phase)" {
		t.Fatalf("history top = %+v", line.Top)
	}
}

func TestParseTimingsArgs(t *testing.T) {
	cmd, err := Parse([]string{"timings", "--dir", "/x", "--mode", "since", "--status", "2"})
	if err != nil {
		t.Fatal(err)
	}
	if cmd.Kind != KindTimings || cmd.Timings != (TimingsArgs{Dir: "/x", Mode: "since", Status: 2}) {
		t.Fatalf("cmd = %+v", cmd)
	}
	for _, bad := range [][]string{
		{"timings", "--mode", "staged", "--status", "0"},
		{"timings", "--dir", "/x", "--mode", "nope", "--status", "0"},
		{"timings", "--dir", "/x", "--mode", "staged"},
		{"timings", "--dir", "/x", "--mode", "staged", "--status", "x"},
		{"timings", "--dir", "/x", "--mode", "staged", "--status", "0", "--extra"},
	} {
		if _, err := Parse(bad); err == nil {
			t.Fatalf("Parse(%v) took it", bad)
		}
	}
}

func assertSums(t *testing.T, got, want map[string]int64) {
	t.Helper()
	if len(got) != len(want) {
		t.Fatalf("sums = %v, want %v", got, want)
	}
	for k, v := range want {
		if got[k] != v {
			t.Fatalf("sums[%q] = %d, want %d (all: %v)", k, got[k], v, got)
		}
	}
}

func writeFile(t *testing.T, path, body string) {
	t.Helper()
	if err := os.WriteFile(path, []byte(body), 0o600); err != nil {
		t.Fatal(err)
	}
}
