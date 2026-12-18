package main

import (
	"encoding/xml"
	"errors"
	"os"
	"path/filepath"
	"reflect"
	"strings"
	"testing"
)

const hubImport = "/hub/Tvrmsmith.Analyzers.Local.props"

func scopeArgs(key, registry string) ScopePropsArgs {
	return ScopePropsArgs{Key: key, Registry: registry, Import: hubImport}
}

func scopeOrFail(t *testing.T, args ScopePropsArgs) string {
	t.Helper()
	answer, err := scopeProps(args)
	if err != nil {
		t.Fatal(err)
	}
	return answer
}

func read(t *testing.T, path string) string {
	t.Helper()
	data, err := os.ReadFile(path) //nolint:gosec // G304: path under this test's own TempDir
	if err != nil {
		t.Fatal(err)
	}
	return string(data)
}

func isAdopted(t *testing.T, key, registry string) bool {
	t.Helper()
	got, err := adopted(AdoptedArgs{Language: "csharp", Key: key, Registry: registry})
	if err != nil {
		t.Fatal(err)
	}
	return got
}

// The conditions every Import in the file carries, as MSBuild reads them.
func decodedConditions(t *testing.T, content string) []string {
	t.Helper()
	var project struct {
		Imports []struct {
			Condition string `xml:"Condition,attr"`
		} `xml:"Import"`
	}
	if err := xml.Unmarshal([]byte(strings.TrimPrefix(content, "\ufeff")), &project); err != nil {
		t.Fatalf("%v in %q", err, content)
	}
	var conditions []string
	for _, imp := range project.Imports {
		conditions = append(conditions, imp.Condition)
	}
	return conditions
}

func TestScopingConditionEscapesForMSBuild(t *testing.T) {
	want := `$(MSBuildProjectDirectory.StartsWith('/Users/you/dev/it%27s/')) or '$(MSBuildProjectDirectory)' == '/Users/you/dev/it%27s'`
	if got := scopingCondition("/Users/you/dev/it's"); got != want {
		t.Errorf("scopingCondition = %q, want %q", got, want)
	}
}

func TestScopePropsCreatesTheFileBootstrapWrote(t *testing.T) {
	registry := filepath.Join(t.TempDir(), "coding-standards.props")

	answer := scopeOrFail(t, scopeArgs(repoKey, registry))

	if answer != propsCreated {
		t.Errorf("answer = %q, want created", answer)
	}
	if got, want := read(t, registry), "<Project>\n"+bootstrapImport+"\n</Project>\n"; got != want {
		t.Errorf("file = %q, want %q", got, want)
	}
	if !isAdopted(t, repoKey, registry) {
		t.Error("the created file does not read as adopted")
	}
}

// Each of these broke the file for every build on the machine, broke the
// condition, or left a condition that never matched.
func TestScopePropsEscapesEveryPath(t *testing.T) {
	for _, c := range []struct{ key, escaped string }{
		{"/Users/you/dev/R&D", "/Users/you/dev/R&D"},
		{"/Users/you/dev/it's", "/Users/you/dev/it%27s"},
		{`/Users/you/dev/a"b`, `/Users/you/dev/a"b`},
		{"/Users/you/dev/x<y", "/Users/you/dev/x<y"},
		{"/Users/you/dev/p%41q", "/Users/you/dev/p%2541q"},
		{"/Users/you/dev/d$(Foo)", "/Users/you/dev/d%24(Foo)"},
		{"/Users/you/dev/s;t", "/Users/you/dev/s%3Bt"},
		{"/Users/you/dev/at@x", "/Users/you/dev/at%40x"},
	} {
		key := c.key
		t.Run(key, func(t *testing.T) {
			registry := filepath.Join(t.TempDir(), "coding-standards.props")
			scopeOrFail(t, scopeArgs(key, registry))
			first := read(t, registry)

			want := []string{"$(MSBuildProjectDirectory.StartsWith('" + c.escaped + "/')) or '$(MSBuildProjectDirectory)' == '" + c.escaped + "'"}
			if got := decodedConditions(t, first); !reflect.DeepEqual(got, want) {
				t.Errorf("conditions = %q, want %q", got, want)
			}
			if !isAdopted(t, key, registry) {
				t.Error("the written file does not read as adopted")
			}
			if answer := scopeOrFail(t, scopeArgs(key, registry)); answer != propsScoped || read(t, registry) != first {
				t.Errorf("rerun answered %q and left %q, want scoped and the file unchanged", answer, read(t, registry))
			}
		})
	}
}

func TestScopePropsWidensAnOlderCondition(t *testing.T) {
	other := strings.ReplaceAll(bootstrapImport, repoKey, repoKey+"-other")
	older := `  <Import Project="` + hubImport + `"` + "\n" + `          Condition="$(MSBuildProjectDirectory.StartsWith('` + repoKey + `/'))" />`
	registry := write(t, "<Project>\n  <!-- hand note -->\n"+other+"\n"+older+"\n</Project>\n")

	answer := scopeOrFail(t, scopeArgs(repoKey, registry))

	if want := "<Project>\n  <!-- hand note -->\n" + other + "\n" + bootstrapImport + "\n</Project>\n"; answer != propsWidened || read(t, registry) != want {
		t.Errorf("answered %q and wrote %q, want widened to %q", answer, read(t, registry), want)
	}
}

// An older bootstrap wrote the apostrophe raw, which MSBuild cannot parse.
func TestScopePropsRepairsARawQuote(t *testing.T) {
	key := "/Users/you/dev/it's"
	registry := write(t, `<Project><Import Project="x" Condition="$(MSBuildProjectDirectory.StartsWith('`+key+`/'))" /></Project>`)

	answer := scopeOrFail(t, scopeArgs(key, registry))

	if got, want := decodedConditions(t, read(t, registry)), []string{scopingCondition(key)}; answer != propsWidened || !reflect.DeepEqual(got, want) {
		t.Errorf("answered %q with conditions %q, want widened to %q", answer, got, want)
	}
}

func TestScopePropsAddsBeforeTheRootEndTag(t *testing.T) {
	other := strings.ReplaceAll(bootstrapImport, repoKey, repoKey+"-other")
	cases := []struct{ name, before, after string }{
		{"after another repo's Import", "<Project>\n" + other + "\n</Project>\n", "<Project>\n" + other + "\n" + bootstrapImport + "\n</Project>\n"},
		{"into a self-closed root", "<Project />\n", "<Project>\n" + bootstrapImport + "\n</Project>\n"},
		{"after a byte order mark", "\ufeff<Project>\n</Project>\n", "\ufeff<Project>\n" + bootstrapImport + "\n</Project>\n"},
		{"into a namespaced root", `<m:Project xmlns:m="urn:x"/>`, "<m:Project xmlns:m=\"urn:x\">\n" + bootstrapImport + "\n</m:Project>"},
	}
	for _, c := range cases {
		t.Run(c.name, func(t *testing.T) {
			registry := write(t, c.before)

			answer := scopeOrFail(t, scopeArgs(repoKey, registry))

			if answer != propsAdded || read(t, registry) != c.after {
				t.Errorf("answered %q and wrote %q, want added as %q", answer, read(t, registry), c.after)
			}
			if !isAdopted(t, repoKey, registry) {
				t.Error("the edited file does not read as adopted")
			}
		})
	}
}

func TestScopePropsKeepsTheFileMode(t *testing.T) {
	registry := write(t, "<Project>\n</Project>\n")
	//nolint:gosec // G302: a mode other than CreateTemp's 0600, so keeping it is observable
	if err := os.Chmod(registry, 0o644); err != nil {
		t.Fatal(err)
	}

	scopeOrFail(t, scopeArgs(repoKey, registry))

	info, err := os.Stat(registry)
	if err != nil {
		t.Fatal(err)
	}
	if info.Mode().Perm() != 0o644 {
		t.Errorf("mode = %v, want 0644", info.Mode().Perm())
	}
}

// A raw ampersand from an older bootstrap leaves nothing a parser can find
// entries in, so the file is refused as it stands rather than appended to.
func TestScopePropsRefusesAFileMSBuildCannotLoad(t *testing.T) {
	broken := strings.ReplaceAll("<Project>\n"+bootstrapImport+"\n</Project>\n", repoKey, "/Users/you/dev/R&D")
	registry := write(t, broken)
	var stdout, stderr strings.Builder

	code := run(Command{Kind: KindScopeProps, ScopeProps: scopeArgs("/Users/you/dev/other", registry)}, &stdout, &stderr)

	if code != 1 || stdout.String() != "" || !strings.Contains(stderr.String(), "is not well-formed XML") {
		t.Errorf("exit %d, stdout %q, stderr %q, want exit 1 naming the malformed file", code, stdout.String(), stderr.String())
	}
	if read(t, registry) != broken {
		t.Error("the malformed file was changed")
	}
}

func TestParseScopePropsReadsEveryFlag(t *testing.T) {
	cmd, err := Parse([]string{"scope-props", "--registry-key", "/r", "--registry", "/p.props", "--import", "/i.props"})
	if err != nil {
		t.Fatal(err)
	}
	want := ScopePropsArgs{Key: "/r", Registry: "/p.props", Import: "/i.props"}
	if cmd.Kind != KindScopeProps || cmd.ScopeProps != want {
		t.Errorf("Parse = %+v, want scope-props over %+v", cmd, want)
	}
}

func TestParseScopePropsRefusesAnIncompleteCall(t *testing.T) {
	cases := []struct {
		args []string
		want string
	}{
		{[]string{"scope-props", "--registry", "/p", "--import", "/i"}, "scope-props: --registry-key is required"},
		{[]string{"scope-props", "--registry-key", "/r", "--import", "/i"}, "scope-props: --registry is required"},
		{[]string{"scope-props", "--registry-key", "/r", "--registry", "/p"}, "scope-props: --import is required"},
		{[]string{"scope-props", "--registry-key", "/r", "--registry", "/p", "--import", "/i", "--staged"}, "scope-props: unknown argument '--staged'"},
		{[]string{"scope-props", "--registry-key"}, "--registry-key needs a value"},
	}
	for _, c := range cases {
		_, err := Parse(c.args)
		var ue *UsageError
		if !errors.As(err, &ue) || ue.Problem != c.want {
			t.Errorf("Parse(%v) = %v, want the usage error %q", c.args, err, c.want)
		}
	}
}
