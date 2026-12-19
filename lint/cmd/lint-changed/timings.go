package main

import (
	"bufio"
	"bytes"
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"time"
)

// timingsTop is how many entries each language's table shows.
const timingsTop = 10

// timingStep is one span the dispatcher timed, in microseconds since the
// epoch. A step whose Name equals its Lang is a whole language branch (or the
// filter); any other step is one package, module or project inside it.
type timingStep struct {
	Lang, Name string
	Start, End int64
}

// timingItem is one rule, analyzer or pseudo entry with its summed time.
type timingItem struct {
	Name   string
	Micros int64
}

// timingBreakdown is what one tool reported about where a language's time
// went, summed over every source of that format the run recorded for it. A
// language has one per format, since a TypeScript run can mix packages ESLint
// timed by rule with packages bun lint timed by phase.
type timingBreakdown struct {
	Lang   string
	Format string
	Unit   string
	About  string
	Notes  []string
	sums   map[string]int64
}

func (b *timingBreakdown) add(name string, micros int64) {
	if b.sums == nil {
		b.sums = map[string]int64{}
	}
	b.sums[name] += micros
}

// items is the breakdown, slowest first, ties by name.
func (b *timingBreakdown) items() []timingItem {
	out := make([]timingItem, 0, len(b.sums))
	for name, us := range b.sums {
		out = append(out, timingItem{Name: name, Micros: us})
	}
	sort.Slice(out, func(i, j int) bool {
		if out[i].Micros != out[j].Micros {
			return out[i].Micros > out[j].Micros
		}
		return out[i].Name < out[j].Name
	})
	return out
}

// timingFormats is how each source format is labelled in the table. history
// names the format's top entries in timings.jsonl: empty for a language's own
// linter, which keeps the bare language as its key.
var timingFormats = map[string]struct{ unit, about, history string }{
	"eslint":   {"rules", "ESLint --stats, summed over every file linted; (parse) is parsing time", ""},
	"golangci": {"analyzers", "golangci-lint -v, summed over its parallel workers; it prints only its 10 slowest per module; (load packages) is package loading", ""},
	"msbuild":  {"analyzers", "Roslyn ReportAnalyzer, summed; analyzers run in parallel, so the sum can pass the wall time", ""},
	"bun":      {"bun lint phases", "bun lint --timing, summed over every package it linted; it has no per-rule times. (threads) phases are summed over its threads; they and (loading JavaScript plugins) fall inside the wall phases", "bun"},
}

// historyKey is the key a breakdown's top entries go under in timings.jsonl.
func (b *timingBreakdown) historyKey() string {
	if suffix := timingFormats[b.Format].history; suffix != "" {
		return b.Lang + "/" + suffix
	}
	return b.Lang
}

// langBreakdowns is every breakdown recorded for lang in a fixed order: its
// notes, then its own linter's, then any other format's, such as bun's.
func langBreakdowns(breakdowns map[string]*timingBreakdown, lang string) []*timingBreakdown {
	var out []*timingBreakdown
	for _, b := range breakdowns {
		if b.Lang == lang {
			out = append(out, b)
		}
	}
	rank := func(b *timingBreakdown) int {
		switch {
		case b.Format == "note":
			return 0
		case timingFormats[b.Format].history == "":
			return 1
		default:
			return 2
		}
	}
	sort.Slice(out, func(i, j int) bool {
		if ri, rj := rank(out[i]), rank(out[j]); ri != rj {
			return ri < rj
		}
		return out[i].Format < out[j].Format
	})
	return out
}

// runTimings reads what one --timings run recorded, prints the table to
// stderr, writes the trace and appends the history line. The dispatcher
// ignores the exit status: 1 only says a file could not be read or written.
func runTimings(ta TimingsArgs, _, stderr io.Writer) int {
	steps, err := readTimingSteps(filepath.Join(ta.Dir, "steps.tsv"))
	if err != nil {
		_, _ = fmt.Fprintln(stderr, err)
		return 1
	}
	breakdowns, warnings := readTimingSources(filepath.Join(ta.Dir, "sources.tsv"))
	for _, w := range warnings {
		_, _ = fmt.Fprintf(stderr, "lint-changed timings: %s\n", w)
	}

	now := time.Now()
	repo, branch, head := gitOrigin(), gitBranch(), gitHead()
	dir := stateDir()
	tracePath := filepath.Join(dir, "timings", now.UTC().Format("20060102T150405Z")+"-"+randomHex(4)+".json")

	printTimings(stderr, steps, breakdowns)

	status := 0
	trace, err := buildTrace(steps, breakdowns, map[string]any{
		"repo": repo, "branch": branch, "head": head, "mode": ta.Mode, "status": ta.Status,
	})
	if err == nil {
		err = writeNewFile(tracePath, trace)
	}
	if err != nil {
		_, _ = fmt.Fprintf(stderr, "lint-changed timings: %v\n", err)
		tracePath, status = "", 1
	} else {
		_, _ = fmt.Fprintf(stderr, "trace:   %s (open it in https://ui.perfetto.dev)\n", tracePath)
	}

	line, err := json.Marshal(historyLine(now, repo, branch, head, ta, tracePath, steps, breakdowns))
	if err == nil {
		err = appendStateLog("timings.jsonl", "timings history", append(line, '\n'))
	}
	if err != nil {
		_, _ = fmt.Fprintf(stderr, "lint-changed timings: %v\n", err)
		return 1
	}
	_, _ = fmt.Fprintf(stderr, "history: %s\n", filepath.Join(dir, "timings.jsonl"))
	return status
}

// readTimingSteps reads the dispatcher's tab-separated lang, name, start and
// end lines. A line that does not parse is skipped, never fatal.
func readTimingSteps(path string) ([]timingStep, error) {
	body, err := os.ReadFile(path) //nolint:gosec // G304: the dispatcher names its own scratch file
	if err != nil {
		return nil, fmt.Errorf("reading timing steps: %w", err)
	}
	var steps []timingStep
	for _, line := range strings.Split(string(body), "\n") {
		f := strings.Split(line, "\t")
		if len(f) != 4 {
			continue
		}
		start, err1 := strconv.ParseInt(f[2], 10, 64)
		end, err2 := strconv.ParseInt(f[3], 10, 64)
		if err1 != nil || err2 != nil || end < start {
			continue
		}
		steps = append(steps, timingStep{Lang: f[0], Name: f[1], Start: start, End: end})
	}
	return steps, nil
}

// readTimingSources parses each source the dispatcher recorded, a line of
// format, lang, label and file (or, for format note, the note's text). A
// missing sources file means no language recorded one.
func readTimingSources(path string) (map[string]*timingBreakdown, []string) {
	out := map[string]*timingBreakdown{}
	body, err := os.ReadFile(path) //nolint:gosec // G304: the dispatcher names its own scratch file
	if errors.Is(err, os.ErrNotExist) {
		return out, nil
	}
	if err != nil {
		return out, []string{fmt.Sprintf("reading timing sources: %v", err)}
	}
	var warnings []string
	for _, line := range strings.Split(string(body), "\n") {
		f := strings.Split(line, "\t")
		if len(f) != 4 {
			continue
		}
		format, lang, label, arg := f[0], f[1], f[2], f[3]
		key := lang + "\t" + format
		b := out[key]
		if b == nil {
			b = &timingBreakdown{Lang: lang, Format: format}
			out[key] = b
		}
		if format == "note" {
			b.Notes = append(b.Notes, arg)
			continue
		}
		meta, known := timingFormats[format]
		if !known {
			warnings = append(warnings, fmt.Sprintf("unknown timing source format %q", format))
			continue
		}
		b.Unit, b.About = meta.unit, meta.about
		if err := parseTimingSource(format, arg, b); err != nil {
			warnings = append(warnings, fmt.Sprintf("%s: %v", label, err))
		}
	}
	return out, warnings
}

func parseTimingSource(format, path string, b *timingBreakdown) error {
	body, err := os.ReadFile(path) //nolint:gosec // G304: the dispatcher names its own scratch file
	if err != nil {
		return err
	}
	switch format {
	case "eslint":
		return parseESLintStats(body, b)
	case "golangci":
		parseGolangciStages(body, b)
	case "msbuild":
		parseMSBuildAnalyzers(body, b)
	case "bun":
		parseBunTiming(body, b)
	}
	return nil
}

// parseESLintStats sums the per-rule and parse times of an ESLint JSON report
// written with --stats. Times there are in milliseconds.
func parseESLintStats(body []byte, b *timingBreakdown) error {
	if len(bytes.TrimSpace(body)) == 0 {
		return nil
	}
	var results []struct {
		Stats *struct {
			Times struct {
				Passes []struct {
					Parse struct {
						Total float64 `json:"total"`
					} `json:"parse"`
					Rules map[string]struct {
						Total float64 `json:"total"`
					} `json:"rules"`
					Fix struct {
						Total float64 `json:"total"`
					} `json:"fix"`
				} `json:"passes"`
			} `json:"times"`
		} `json:"stats"`
	}
	if err := json.Unmarshal(body, &results); err != nil {
		return fmt.Errorf("reading ESLint stats: %w", err)
	}
	for _, r := range results {
		if r.Stats == nil {
			continue
		}
		for _, p := range r.Stats.Times.Passes {
			b.add("(parse)", msToMicros(p.Parse.Total))
			if p.Fix.Total > 0 {
				b.add("(fix)", msToMicros(p.Fix.Total))
			}
			for rule, t := range p.Rules {
				b.add(rule, msToMicros(t.Total))
			}
		}
	}
	return nil
}

var (
	golangciStages = regexp.MustCompile(`analyzers took \S+ with top \d+ stages: ([^"]*)"`)
	golangciLoad   = regexp.MustCompile(`\[loader\] Go packages loading at mode .* took ([0-9][^"\s]*)"`)
)

// parseGolangciStages reads golangci-lint -v's log: the analyzer stage list
// (only its slowest ten) and the package loading time.
func parseGolangciStages(body []byte, b *timingBreakdown) {
	sc := bufio.NewScanner(bytes.NewReader(body))
	sc.Buffer(make([]byte, 0, 64*1024), 4*1024*1024)
	for sc.Scan() {
		line := sc.Text()
		if m := golangciLoad.FindStringSubmatch(line); m != nil {
			if d, err := time.ParseDuration(m[1]); err == nil {
				b.add("(load packages)", d.Microseconds())
			}
			continue
		}
		m := golangciStages.FindStringSubmatch(line)
		if m == nil {
			continue
		}
		for _, stage := range strings.Split(m[1], ", ") {
			name, dur, ok := strings.Cut(stage, ": ")
			if !ok {
				continue
			}
			if d, err := time.ParseDuration(dur); err == nil {
				b.add(name, d.Microseconds())
			}
		}
	}
}

var msbuildRow = regexp.MustCompile(`^\s*(?:\d+>)?\s*(<?[0-9.]+)\s+<?[0-9]+\s+(\S.*?)\s*$`)

// parseMSBuildAnalyzers reads the "Total analyzer execution time" tables of a
// detailed MSBuild log built with ReportAnalyzer. Each analyzer's seconds are
// summed over every project and target framework; an assembly's total row is
// skipped so nothing counts twice, and the generator table is ignored.
func parseMSBuildAnalyzers(body []byte, b *timingBreakdown) {
	sc := bufio.NewScanner(bytes.NewReader(body))
	sc.Buffer(make([]byte, 0, 64*1024), 4*1024*1024)
	in := false
	for sc.Scan() {
		line := sc.Text()
		switch {
		case strings.Contains(line, "Total analyzer execution time:"):
			in = true
			continue
		case !in:
			continue
		case strings.Contains(line, "Time (s)"):
			continue
		}
		m := msbuildRow.FindStringSubmatch(line)
		if m == nil {
			in = false
			continue
		}
		if strings.Contains(m[2], ", Version=") {
			continue
		}
		secs := 0.0
		if !strings.HasPrefix(m[1], "<") {
			secs, _ = strconv.ParseFloat(m[1], 64)
		}
		b.add(shortAnalyzerName(m[2]), int64(secs*1e6))
	}
}

// shortAnalyzerName drops an analyzer type's namespace and keeps its IDs:
// "Ns.Sub.FooAnalyzer (CA1, CA2)" is "FooAnalyzer (CA1, CA2)".
func shortAnalyzerName(full string) string {
	typ, ids, hasIDs := strings.Cut(full, " (")
	if i := strings.LastIndex(typ, "."); i >= 0 {
		typ = typ[i+1:]
	}
	if hasIDs {
		return typ + " (" + ids
	}
	return typ
}

var (
	bunWall    = regexp.MustCompile(`^\s*wall: (.*)$`)
	bunThreads = regexp.MustCompile(`^\s*all threads: (.*)$`)
	bunJS      = regexp.MustCompile(`^\s*JavaScript: .* in ([0-9.]+)ms`)
	bunPhase   = regexp.MustCompile(`^([0-9.]+)ms (.+)$`)
)

// parseBunTiming reads the phase lines bun lint --timing prints after its
// summary, one block per run. The wall phases are kept as they are, and
// whatever of the total they leave out becomes (not in a named phase), so the
// wall entries add up to bun's own total. The all-threads phases are summed
// over bun's threads and overlap the wall phases, so they carry a (threads)
// suffix. (loading JavaScript plugins) is the time bun's JavaScript engines
// spent loading the config's plugins, which overlaps the wall phases too.
func parseBunTiming(body []byte, b *timingBreakdown) {
	sc := bufio.NewScanner(bytes.NewReader(body))
	sc.Buffer(make([]byte, 0, 64*1024), 4*1024*1024)
	for sc.Scan() {
		line := sc.Text()
		if m := bunWall.FindStringSubmatch(line); m != nil {
			var named, total int64
			for _, part := range strings.Split(m[1], ", ") {
				p := bunPhase.FindStringSubmatch(part)
				if p == nil {
					continue
				}
				ms, err := strconv.ParseFloat(p[1], 64)
				if err != nil {
					continue
				}
				if p[2] == "total" {
					total = msToMicros(ms)
					continue
				}
				named += msToMicros(ms)
				if ms > 0 {
					b.add(p[2], msToMicros(ms))
				}
			}
			if total > named {
				b.add("(not in a named phase)", total-named)
			}
			continue
		}
		if m := bunThreads.FindStringSubmatch(line); m != nil {
			for _, part := range strings.Split(m[1], ", ") {
				p := bunPhase.FindStringSubmatch(part)
				if p == nil {
					continue
				}
				if ms, err := strconv.ParseFloat(p[1], 64); err == nil && ms > 0 {
					b.add(p[2]+" (threads)", msToMicros(ms))
				}
			}
			continue
		}
		if m := bunJS.FindStringSubmatch(line); m != nil {
			if ms, err := strconv.ParseFloat(m[1], 64); err == nil && ms > 0 {
				b.add("(loading JavaScript plugins)", msToMicros(ms))
			}
		}
	}
}

// langSteps is the whole-branch steps, in the order they ran.
func langSteps(steps []timingStep) []timingStep {
	var out []timingStep
	for _, s := range steps {
		if s.Name == s.Lang {
			out = append(out, s)
		}
	}
	return out
}

func stepSpan(steps []timingStep) (int64, int64) {
	if len(steps) == 0 {
		return 0, 0
	}
	first, last := steps[0].Start, steps[0].End
	for _, s := range steps[1:] {
		first, last = min(first, s.Start), max(last, s.End)
	}
	return first, last
}

func printTimings(w io.Writer, steps []timingStep, breakdowns map[string]*timingBreakdown) {
	top := langSteps(steps)
	first, last := stepSpan(top)
	_, _ = fmt.Fprintln(w, "\nlint timings, wall time:")
	for _, s := range top {
		_, _ = fmt.Fprintf(w, "  %-8s %9s\n", s.Lang, formatMicros(s.End-s.Start))
	}
	_, _ = fmt.Fprintf(w, "  %-8s %9s\n", "total", formatMicros(last-first))

	for _, s := range top {
		for _, b := range langBreakdowns(breakdowns, s.Lang) {
			for _, n := range b.Notes {
				_, _ = fmt.Fprintf(w, "\n%s: %s\n", s.Lang, n)
			}
			items := b.items()
			if len(items) == 0 {
				continue
			}
			shown := items[:min(timingsTop, len(items))]
			_, _ = fmt.Fprintf(w, "\n%s: slowest %d of %d %s (%s)\n", s.Lang, len(shown), len(items), b.Unit, b.About)
			for _, it := range shown {
				_, _ = fmt.Fprintf(w, "  %9s  %s\n", formatMicros(it.Micros), it.Name)
			}
		}
	}
	_, _ = fmt.Fprintln(w)
}

// traceEvent is one Chrome trace event; ts and dur are in microseconds.
type traceEvent struct {
	Name string         `json:"name"`
	Cat  string         `json:"cat,omitempty"`
	Ph   string         `json:"ph"`
	TS   int64          `json:"ts"`
	Dur  *int64         `json:"dur,omitempty"`
	PID  int            `json:"pid"`
	TID  int            `json:"tid"`
	Args map[string]any `json:"args,omitempty"`
}

// buildTrace lays the run out in the Chrome trace event format's JSON object
// form. Thread 1 is the run as it happened: each language branch with its
// packages, modules or projects nested inside. Each language with a breakdown
// gets a thread of its own whose slices sit end to end, slowest first, from
// the branch's start: summed times, not a timeline.
func buildTrace(steps []timingStep, breakdowns map[string]*timingBreakdown, meta map[string]any) ([]byte, error) {
	top := langSteps(steps)
	origin, _ := stepSpan(steps)
	events := []traceEvent{
		meta1("process_name", 0, map[string]any{"name": "lint-changed"}),
		meta1("thread_name", 1, map[string]any{"name": "run (wall time)"}),
		meta1("thread_sort_index", 1, map[string]any{"sort_index": 0}),
	}
	for _, s := range steps {
		dur := s.End - s.Start
		cat := "step"
		if s.Name != s.Lang {
			cat = "unit"
		}
		events = append(events, traceEvent{
			Name: s.Name, Cat: cat, Ph: "X", TS: s.Start - origin, Dur: &dur, PID: 1, TID: 1,
			Args: map[string]any{"lang": s.Lang, "ms": float64(dur) / 1000},
		})
	}
	tid := 1
	for _, s := range top {
		for _, b := range langBreakdowns(breakdowns, s.Lang) {
			if len(b.sums) == 0 {
				continue
			}
			tid++
			events = append(events,
				meta1("thread_name", tid, map[string]any{"name": s.Lang + " " + b.Unit + " (summed, not a timeline)"}),
				meta1("thread_sort_index", tid, map[string]any{"sort_index": tid}),
			)
			at := s.Start - origin
			for _, it := range b.items() {
				dur := it.Micros
				events = append(events, traceEvent{
					Name: it.Name, Cat: s.Lang, Ph: "X", TS: at, Dur: &dur, PID: 1, TID: tid,
					Args: map[string]any{"ms": float64(dur) / 1000},
				})
				at += dur
			}
		}
	}
	return json.MarshalIndent(map[string]any{
		"traceEvents":     events,
		"displayTimeUnit": "ms",
		"otherData":       meta,
	}, "", " ")
}

func meta1(name string, tid int, args map[string]any) traceEvent {
	return traceEvent{Name: name, Ph: "M", PID: 1, TID: tid, Args: args}
}

// timingsHistoryLine is one line of timings.jsonl; field order is the format.
type timingsHistoryLine struct {
	TS      int64                     `json:"ts"`
	Repo    string                    `json:"repo"`
	Branch  string                    `json:"branch"`
	Head    string                    `json:"head"`
	Mode    string                    `json:"mode"`
	Status  int                       `json:"status"`
	Trace   string                    `json:"trace"`
	TotalMS float64                   `json:"total_ms"`
	StepsMS map[string]float64        `json:"steps_ms"`
	Top     map[string][]timingsTopMS `json:"top"`
}

type timingsTopMS struct {
	Name string  `json:"name"`
	MS   float64 `json:"ms"`
}

func historyLine(now time.Time, repo, branch, head string, ta TimingsArgs, trace string,
	steps []timingStep, breakdowns map[string]*timingBreakdown,
) timingsHistoryLine {
	top := langSteps(steps)
	first, last := stepSpan(top)
	line := timingsHistoryLine{
		TS: now.Unix(), Repo: repo, Branch: branch, Head: head, Mode: ta.Mode, Status: ta.Status,
		Trace: trace, TotalMS: microsToMS(last - first),
		StepsMS: map[string]float64{}, Top: map[string][]timingsTopMS{},
	}
	for _, s := range top {
		line.StepsMS[s.Lang] = microsToMS(s.End - s.Start)
		for _, b := range langBreakdowns(breakdowns, s.Lang) {
			items := b.items()
			for _, it := range items[:min(3, len(items))] {
				key := b.historyKey()
				line.Top[key] = append(line.Top[key], timingsTopMS{Name: it.Name, MS: microsToMS(it.Micros)})
			}
		}
	}
	return line
}

func msToMicros(ms float64) int64 { return int64(ms * 1000) }

func microsToMS(us int64) float64 { return float64(us/10) / 100 }

func formatMicros(us int64) string {
	switch {
	case us < 1000:
		return "<1ms"
	case us < 1_000_000:
		return fmt.Sprintf("%dms", us/1000)
	default:
		return fmt.Sprintf("%.2fs", float64(us)/1e6)
	}
}

func randomHex(n int) string {
	b := make([]byte, n)
	if _, err := rand.Read(b); err != nil {
		return strconv.FormatInt(time.Now().UnixNano(), 16)
	}
	return hex.EncodeToString(b)
}

// writeNewFile writes data to a path that must not exist yet, so a run never
// overwrites an earlier run's trace.
func writeNewFile(path string, data []byte) error {
	if err := os.MkdirAll(filepath.Dir(path), 0o750); err != nil {
		return fmt.Errorf("creating trace directory: %w", err)
	}
	f, err := os.OpenFile(path, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0o600) //nolint:gosec // G304: path under the state directory
	if err != nil {
		return fmt.Errorf("creating trace: %w", err)
	}
	if _, err := f.Write(data); err != nil {
		_ = f.Close()
		return fmt.Errorf("writing trace %s: %w", path, err)
	}
	return f.Close()
}
