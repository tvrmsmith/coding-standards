package gitscope

import (
	"fmt"
	"maps"
	"slices"
	"strings"
	"testing"

	"github.com/tvrmsmith/coding-standards/internal/srcpath"
)

const movedFileLines = 40

// movedFile is a file of movedFileLines lines, each carrying label, whose line
// 20 is the one given.
func movedFile(label, line20 string) string {
	var b strings.Builder
	for i := 1; i <= movedFileLines; i++ {
		if i == 20 {
			b.WriteString(line20 + "\n")
			continue
		}
		fmt.Fprintf(&b, "// %s %d\n", label, i)
	}
	return b.String()
}

// movesRepo commits files, then replaces the whole tree with moved and stages
// the result.
func movesRepo(t *testing.T, files, moved map[string]string) (Repo, string) {
	t.Helper()
	dir := t.TempDir()
	fixtureGit(t, dir, "init", "--quiet")
	for rel, content := range files {
		writeFixtureFile(t, dir, rel, content)
	}
	fixtureGit(t, dir, "add", "--all")
	fixtureGit(t, dir, "commit", "--quiet", "-m", "base")
	fixtureGit(t, dir, "rm", "--quiet", "-r", ".")
	for rel, content := range moved {
		writeFixtureFile(t, dir, rel, content)
	}
	fixtureGit(t, dir, "add", "--all")
	return fixtureRepo(t, dir), dir
}

func followedMoves(t *testing.T, repo Repo) map[srcpath.Path][]int {
	t.Helper()
	touched, err := repo.TouchedLinesFollowingMoves(Base{Ref: "HEAD", Commit: fixtureHead(t, repo)})
	if err != nil {
		t.Fatal(err)
	}
	return touched
}

// Two files, because a rename limit of 1 still pairs a single one.
func TestFollowingMovesIgnoresTheRepositorysRenameConfig(t *testing.T) {
	repo, dir := movesRepo(t,
		map[string]string{"OldA.cs": movedFile("alpha", "// before"), "OldB.cs": movedFile("beta", "// before")},
		map[string]string{"NewA.cs": movedFile("alpha", "// after"), "NewB.cs": movedFile("beta", "// after")})
	want := map[srcpath.Path][]int{"NewA.cs": {20}, "NewB.cs": {20}}

	for _, renames := range []string{"false", "copies"} {
		fixtureGit(t, dir, "config", "diff.renames", renames)
		fixtureGit(t, dir, "config", "diff.renameLimit", "1")

		if got := followedMoves(t, repo); !maps.EqualFunc(got, want, slices.Equal) {
			t.Errorf("under diff.renames=%s the touched lines are %v, want %v", renames, got, want)
		}
	}
}

// The tail swaps two blocks, which the diff algorithms report differently, and
// inserts a block whose first line also opens the next one, which the indent
// heuristic places.
func TestFollowingMovesIgnoresTheRepositorysHunkShapeConfig(t *testing.T) {
	before := movedFile("alpha", "// before") + "x\n{\n}\ny\n{\n}\n" + "// doc\nvoid A()\n\n// doc\nvoid C()\n"
	after := movedFile("alpha", "// after") + "y\n{\n}\nx\n{\n}\n" + "// doc\nvoid A()\n\n// doc\nvoid B()\n\n// doc\nvoid C()\n"
	want := map[srcpath.Path][]int{"New.cs": {20, 41, 44, 50, 51, 52}}

	for _, setting := range [][2]string{
		{"diff.interHunkContext", "100"},
		{"diff.algorithm", "patience"},
		{"diff.custom.algorithm", "patience"},
		{"diff.indentHeuristic", "false"},
	} {
		t.Run(setting[0], func(t *testing.T) {
			repo, dir := movesRepo(t, map[string]string{"Old.cs": before}, map[string]string{"New.cs": after})
			writeFixtureFile(t, dir, ".git/info/attributes", "*.cs diff=custom\n")
			fixtureGit(t, dir, "config", setting[0], setting[1])

			if got := followedMoves(t, repo); !maps.EqualFunc(got, want, slices.Equal) {
				t.Errorf("touched lines are %v, want %v", got, want)
			}
		})
	}
}

// The b directory is the one a reader stripping git's "b/" prefix twice would
// lose.
func TestFollowingMovesKeepsTheNewPathWhole(t *testing.T) {
	before := movedFile("alpha", "// before")
	cases := map[string]struct {
		moved map[string]string
		want  map[srcpath.Path][]int
	}{
		"edited move": {map[string]string{"b/New name.cs": movedFile("alpha", "// after")}, map[srcpath.Path][]int{"b/New name.cs": {20}}},
		"pure move":   {map[string]string{"b/New.cs": before}, nil},
	}
	for name, c := range cases {
		t.Run(name, func(t *testing.T) {
			repo, _ := movesRepo(t, map[string]string{"Old.cs": before}, c.moved)

			if got := followedMoves(t, repo); !maps.EqualFunc(got, c.want, slices.Equal) {
				t.Errorf("touched lines are %v, want %v", got, c.want)
			}
		})
	}
}

// Which of the two git pairs with the deleted file is git's choice.
func TestFollowingMovesCountsTheUnpairedTwinInFull(t *testing.T) {
	body := movedFile("alpha", "// same")
	repo, _ := movesRepo(t, map[string]string{"Old.cs": body}, map[string]string{"b/A.cs": body, "b/B.cs": body})

	got := followedMoves(t, repo)

	if len(got) != 1 {
		t.Fatalf("touched lines are %v, want one of the two new files", got)
	}
	for path, lines := range got {
		if path != "b/A.cs" && path != "b/B.cs" {
			t.Errorf("%s has touched lines, want b/A.cs or b/B.cs", path)
		}
		if len(lines) != movedFileLines {
			t.Errorf("%s has %d touched lines, want all %d", path, len(lines), movedFileLines)
		}
	}
}

// One file past the pinned rename limit.
func TestFollowingMovesCountsEveryFileInFullWhenGitGivesUpPairing(t *testing.T) {
	const count = 1001
	files, moved := map[string]string{}, map[string]string{}
	for i := range count {
		files[fmt.Sprintf("old%d.cs", i)] = fmt.Sprintf("// %d a\n// %d b\n// before\n// %d d\n// %d e\n", i, i, i, i)
		moved[fmt.Sprintf("new%d.cs", i)] = fmt.Sprintf("// %d a\n// %d b\n// after\n// %d d\n// %d e\n", i, i, i, i)
	}
	repo, _ := movesRepo(t, files, moved)

	got := followedMoves(t, repo)

	if len(got) != count {
		t.Fatalf("%d files have touched lines, want %d", len(got), count)
	}
	for path, lines := range got {
		if !slices.Equal(lines, []int{1, 2, 3, 4, 5}) {
			t.Fatalf("%s has touched lines %v, want all five", path, lines)
		}
	}
}
