package main

import (
	"fmt"
	"io"
	"os"
	"path/filepath"
	"slices"
	"strings"

	"github.com/tvrmsmith/coding-standards/internal/gitscope"
	"github.com/tvrmsmith/coding-standards/internal/srcpath"
)

// registryKeyEnv names the registry key directly, for a caller that already
// knows it and whose worktree cannot say. A no-mistakes run is that caller: it
// lints in a detached worktree of the daemon's own bare gate repo, so the main
// checkout resolves to the gate's parent, which is in no registry, and the
// skip is indistinguishable from a clean result.
const registryKeyEnv = "TVRMSMITH_REGISTRY_KEY"

// runRegistryKey prints the path adoption is looked up under, the Go registry
// line and the .NET props condition both, followed by a newline. Exit 0 is the
// key and 1 is no key. There is no fallback: a key naming no adopted checkout
// sends every branch to not_wired, and the gate passes linting nothing.
func runRegistryKey(stdout, stderr io.Writer) int {
	key, err := registryKey()
	if err != nil {
		_, _ = fmt.Fprintln(stderr, err)
		return 1
	}
	if _, err := fmt.Fprintln(stdout, key.Dir()); err != nil {
		_, _ = fmt.Fprintln(stderr, err)
		return 1
	}
	return 0
}

// registryKey resolves every path through its symlinks, because the .NET props
// condition is a StartsWith on the resolved project directory.
func registryKey() (srcpath.Root, error) {
	if named := os.Getenv(registryKeyEnv); named != "" {
		return namedRegistryKey(named)
	}
	repo, err := gitscope.Open()
	if err != nil {
		return srcpath.Root{}, fmt.Errorf("lint-changed: resolving the registry key: %w", err)
	}
	main, err := repo.MainCheckout()
	if err != nil {
		return srcpath.Root{}, fmt.Errorf("lint-changed: resolving the registry key: %w", err)
	}
	return main, nil
}

// namedRegistryKey refuses a value naming no directory rather than passing it
// through. It would match no registry line and no props condition, so a typo in
// the variable would turn the gate into a silent no-op. A caller that names a
// checkout is asserting one exists.
func namedRegistryKey(named string) (srcpath.Root, error) {
	notADir := fmt.Errorf("lint-changed: %s names '%s', which is not a directory", registryKeyEnv, named)
	abs, err := filepath.Abs(named)
	if err != nil {
		return srcpath.Root{}, fmt.Errorf("%w: %w", notADir, err)
	}
	key, err := srcpath.NewRoot(abs)
	if err != nil {
		return srcpath.Root{}, fmt.Errorf("%w: %w", notADir, err)
	}
	//nolint:gosec // G703 traces TVRMSMITH_REGISTRY_KEY, a directory the caller names on purpose, and this stat only checks it is one
	info, err := os.Stat(key.Dir())
	if err != nil {
		return srcpath.Root{}, fmt.Errorf("%w: %w", notADir, err)
	}
	if !info.IsDir() {
		return srcpath.Root{}, notADir
	}
	return srcpath.NewRoot(spelledOnDisk(key.Dir()))
}

// spelledOnDisk is dir with each component spelled the way its parent lists it,
// which is what the shell's `cd && pwd -P` printed. APFS matches a name whatever
// its case or Unicode normalization, EvalSymlinks keeps the spelling the caller
// typed, and bootstrap wrote the registry with pwd -P, so a differently spelled
// override would miss every byte-exact lookup and skip in silence. A parent it
// cannot list keeps the component as typed.
func spelledOnDisk(dir string) string {
	spelled := string(filepath.Separator)
	for _, component := range strings.Split(strings.TrimPrefix(dir, spelled), string(filepath.Separator)) {
		spelled = filepath.Join(spelled, listedSpelling(spelled, component))
	}
	return spelled
}

// listedSpelling is how parent lists component.
func listedSpelling(parent, component string) string {
	entries, err := os.ReadDir(parent)
	if err != nil {
		return component
	}
	names := make([]string, 0, len(entries))
	for _, entry := range entries {
		names = append(names, entry.Name())
	}
	//nolint:gosec // G703 traces TVRMSMITH_REGISTRY_KEY, a directory the caller names on purpose, and this stat only compares identities
	typed, err := os.Stat(filepath.Join(parent, component))
	if err != nil {
		return component
	}
	return spellingAmong(component, names, func(name string) bool {
		//nolint:gosec // G703 traces TVRMSMITH_REGISTRY_KEY into parent, a directory the caller names on purpose, and this stat only compares identities
		info, err := os.Stat(filepath.Join(parent, name))
		return err == nil && os.SameFile(info, typed)
	})
}

// spellingAmong is the name in names that spells component: component itself
// when listed, else the first name sameDir confirms is the directory component
// opens, else component. Every name is a candidate, not only a case fold of
// component, because NFC and NFD spellings of one name differ in more than case.
// The confirmation is what keeps two directories a case-sensitive filesystem
// holds apart from merging.
func spellingAmong(component string, names []string, sameDir func(name string) bool) string {
	if slices.Contains(names, component) {
		return component
	}
	for _, name := range names {
		if sameDir(name) {
			return name
		}
	}
	return component
}
