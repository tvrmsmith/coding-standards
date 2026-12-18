package main

import (
	"bytes"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"strings"
)

// msbuildEscape percent-encodes every character MSBuild gives a meaning
// inside a condition string. A raw ' ends the single-quoted string, and MSBuild
// unescapes %XX and expands $(...) and @(...) before it compares, so a path
// holding any of them would otherwise either break the condition or silently
// never match.
func msbuildEscape(s string) string {
	var b strings.Builder
	for _, r := range s {
		if strings.ContainsRune("%$@';?*", r) {
			_, _ = fmt.Fprintf(&b, "%%%02X", r)
			continue
		}
		b.WriteRune(r)
	}
	return b.String()
}

// attrEscaper escapes for a double-quoted XML attribute, newlines and tabs
// included, which an attribute would otherwise normalise to spaces. It leaves
// ' alone, unlike xml.EscapeText: the condition's own quotes stay readable, and
// a path's quotes are already MSBuild-escaped.
var attrEscaper = strings.NewReplacer(
	"&", "&amp;", "<", "&lt;", ">", "&gt;", `"`, "&quot;",
	"\t", "&#x9;", "\n", "&#xA;", "\r", "&#xD;",
)

func xmlAttr(s string) string {
	return attrEscaper.Replace(s)
}

// prefixBranch is the test for a project under the repository. The trailing
// slash is not cosmetic: without it StartsWith('/a/b') also matches /a/b-other,
// and the blast radius of the props file is the one thing it exists to control.
func prefixBranch(key string) string {
	return "$(MSBuildProjectDirectory.StartsWith('" + key + "/'))"
}

// rootBranch is the test for a project at the repository root.
// MSBuildProjectDirectory carries no trailing slash, so a .csproj sitting at
// the root reports exactly the key and the prefix test can never match it.
func rootBranch(key string) string {
	return "'$(MSBuildProjectDirectory)' == '" + key + "'"
}

// scopingCondition is the Condition bootstrap writes for a repository, as
// MSBuild reads it once the XML is decoded.
func scopingCondition(key string) string {
	escaped := msbuildEscape(key)
	return prefixBranch(escaped) + " or " + rootBranch(escaped)
}

// mentionsKey reports whether a decoded Condition carries the prefix test for
// the key, escaped as bootstrap writes it now or raw as older bootstraps did.
func mentionsKey(condition, key string) bool {
	return strings.Contains(condition, prefixBranch(msbuildEscape(key))) ||
		strings.Contains(condition, prefixBranch(key))
}

func scopesFully(condition, key string) bool {
	escaped := msbuildEscape(key)
	return strings.Contains(condition, prefixBranch(escaped)) && strings.Contains(condition, rootBranch(escaped))
}

// The four answers scope-props prints, one per thing it did to the file.
const (
	propsCreated = "created"
	propsScoped  = "scoped"
	propsWidened = "widened"
	propsAdded   = "added"
)

func runScopeProps(args ScopePropsArgs, stdout, stderr io.Writer) int {
	answer, err := scopeProps(args)
	if err != nil {
		_, _ = fmt.Fprintln(stderr, "lint-changed:", err)
		return 1
	}
	if _, err := fmt.Fprintln(stdout, answer); err != nil {
		_, _ = fmt.Fprintln(stderr, err)
		return 1
	}
	return 0
}

// scopeProps makes the props file carry an Import that scopes the key. It
// decides on the parsed file, the same reading adopted makes, and edits by
// splicing bytes at the offsets the parse found, so everything else in a file
// someone may have edited by hand stays as it was. A file MSBuild cannot load
// is refused untouched: nothing can locate entries in it safely.
func scopeProps(args ScopePropsArgs) (string, error) {
	data, err := os.ReadFile(args.Registry)
	if errors.Is(err, fs.ErrNotExist) {
		content := "<Project>\n" + importElement(args) + "\n</Project>\n"
		//nolint:gosec // G306: a config file in the user's own config home, holding no secret; the mode bootstrap's shell redirect gave it
		if err := os.WriteFile(args.Registry, []byte(content), 0o644); err != nil {
			return "", err
		}
		return propsCreated, nil
	}
	if err != nil {
		return "", err
	}
	doc, err := parseProps(data, args.Registry)
	if err != nil {
		return "", err
	}
	for _, imp := range doc.imports {
		if scopesFully(imp.condition, args.Key) {
			return propsScoped, nil
		}
	}
	edits, answer, err := scopingEdits(doc, args)
	if err != nil {
		return "", err
	}
	return answer, replaceFile(args.Registry, doc.apply(edits))
}

// splice replaces the bytes in at with text.
type splice struct {
	at   span
	text string
}

// scopingEdits rewrites the Condition of every Import that already names the
// key, written by a bootstrap from before the root-project branch or before
// the key was escaped, rather than adding a second Import of the same file.
// With none, it adds one before the root's end tag.
func scopingEdits(doc propsDoc, args ScopePropsArgs) ([]splice, string, error) {
	var edits []splice
	value := `"` + xmlAttr(scopingCondition(args.Key)) + `"`
	for _, imp := range doc.imports {
		if !mentionsKey(imp.condition, args.Key) {
			continue
		}
		at, ok := conditionValueSpan(doc.body[imp.tag.start:imp.tag.end])
		if !ok {
			return nil, "", fmt.Errorf("%s: found no Condition attribute in %q", args.Registry, doc.body[imp.tag.start:imp.tag.end])
		}
		edits = append(edits, splice{span{imp.tag.start + at.start, imp.tag.start + at.end}, value})
	}
	if len(edits) > 0 {
		return edits, propsWidened, nil
	}
	if doc.rootEnd.start < doc.rootEnd.end {
		return []splice{{span{doc.rootEnd.start, doc.rootEnd.start}, importElement(args) + "\n"}}, propsAdded, nil
	}
	return []splice{selfClosedRootEdit(doc, args)}, propsAdded, nil
}

// selfClosedRootEdit opens a root written as <Project /> so it can hold the
// Import, closing it with the root's own name, prefix included.
func selfClosedRootEdit(doc propsDoc, args ScopePropsArgs) splice {
	tag := doc.body[doc.rootStart.start:doc.rootStart.end]
	name := tag[1:]
	if i := bytes.IndexAny(name, " \t\r\n/>"); i >= 0 {
		name = name[:i]
	}
	open := bytes.TrimRight(bytes.TrimSuffix(tag, []byte("/>")), " \t\r\n")
	return splice{doc.rootStart, string(open) + ">\n" + importElement(args) + "\n</" + string(name) + ">"}
}

func importElement(args ScopePropsArgs) string {
	return `  <Import Project="` + xmlAttr(msbuildEscape(args.Import)) + `"` + "\n" +
		`          Condition="` + xmlAttr(scopingCondition(args.Key)) + `" />`
}

// conditionValueSpan finds the quoted value of the unprefixed Condition
// attribute in a start tag the decoder already accepted, quotes included. A
// value cannot hold its own quote character in well-formed XML, so a
// sequential scan of name, '=', quoted value cannot be misled by its content.
func conditionValueSpan(tag []byte) (span, bool) {
	i := bytes.IndexAny(tag, " \t\r\n")
	if i < 0 {
		return span{}, false
	}
	for i < len(tag) {
		for i < len(tag) && isXMLSpace(tag[i]) {
			i++
		}
		nameStart := i
		for i < len(tag) && tag[i] != '=' && !isXMLSpace(tag[i]) && tag[i] != '/' && tag[i] != '>' {
			i++
		}
		if i == nameStart {
			return span{}, false
		}
		name := string(tag[nameStart:i])
		for i < len(tag) && (isXMLSpace(tag[i]) || tag[i] == '=') {
			i++
		}
		if i >= len(tag) {
			return span{}, false
		}
		quote := tag[i]
		end := bytes.IndexByte(tag[i+1:], quote)
		if end < 0 {
			return span{}, false
		}
		valueEnd := i + 1 + end + 1
		if name == "Condition" {
			return span{int64(i), int64(valueEnd)}, true
		}
		i = valueEnd
	}
	return span{}, false
}

func isXMLSpace(c byte) bool {
	return c == ' ' || c == '\t' || c == '\r' || c == '\n'
}

// apply returns the file with every splice made, its byte order mark kept.
// The splices come in file order and never overlap.
func (doc propsDoc) apply(edits []splice) []byte {
	var out bytes.Buffer
	if doc.bom {
		out.WriteString(utf8BOM)
	}
	var at int64
	for _, e := range edits {
		out.Write(doc.body[at:e.at.start])
		out.WriteString(e.text)
		at = e.at.end
	}
	out.Write(doc.body[at:])
	return out.Bytes()
}

// replaceFile swaps the content in through a rename, so every MSBuild
// evaluation on the machine reads the old file or the new one, never half of
// one, and keeps the file's mode.
func replaceFile(path string, content []byte) error {
	info, err := os.Stat(path)
	if err != nil {
		return err
	}
	tmp, err := os.CreateTemp(filepath.Dir(path), filepath.Base(path)+".*")
	if err != nil {
		return err
	}
	if err := fillTemp(tmp, content, info.Mode().Perm()); err != nil {
		_ = os.Remove(tmp.Name())
		return err
	}
	return os.Rename(tmp.Name(), path)
}

func fillTemp(tmp *os.File, content []byte, mode fs.FileMode) error {
	if _, err := tmp.Write(content); err != nil {
		_ = tmp.Close()
		return err
	}
	if err := tmp.Close(); err != nil {
		return err
	}
	return os.Chmod(tmp.Name(), mode)
}
