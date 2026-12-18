package main

import (
	"bytes"
	"encoding/xml"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"strings"

	"github.com/tvrmsmith/coding-standards/lint/internal/lintfind"
)

// runAdopted prints "adopted" or "not-adopted" and exits 0, or exits 1 when
// the registry exists but cannot be read. The third answer is the point: a
// registry the shell could not match read as "not wired", which --staged
// skips in silence, so the commit passed unlinted.
func runAdopted(args AdoptedArgs, stdout, stderr io.Writer) int {
	ok, err := adopted(args)
	if err != nil {
		_, _ = fmt.Fprintln(stderr, "lint-changed:", err)
		return 1
	}
	answer := "not-adopted"
	if ok {
		answer = "adopted"
	}
	if _, err := fmt.Fprintln(stdout, answer); err != nil {
		_, _ = fmt.Fprintln(stderr, err)
		return 1
	}
	return 0
}

// adopted reports whether the registry names the key. A missing registry is
// a machine where nothing was bootstrapped for the language, so it answers
// not adopted rather than broken.
func adopted(args AdoptedArgs) (bool, error) {
	data, err := os.ReadFile(args.Registry)
	if errors.Is(err, fs.ErrNotExist) {
		return false, nil
	}
	if err != nil {
		return false, err
	}
	if args.Language == lintfind.LanguageGo {
		return goRegistryNames(string(data), args.Key), nil
	}
	return propsScopes(data, args.Key, args.Registry)
}

// goRegistryNames reads the Go registry, one repository path per line. Each
// line is cleaned before comparing, so a CRLF line ending or a trailing slash
// from a hand edit still names its repository.
func goRegistryNames(registry, key string) bool {
	want := filepath.Clean(key)
	for _, line := range strings.Split(registry, "\n") {
		line = strings.TrimSuffix(line, "\r")
		if line != "" && filepath.Clean(line) == want {
			return true
		}
	}
	return false
}

// propsScopes reports whether the props file carries an Import whose
// Condition scopes the key, the condition bootstrap writes and MSBuild tests.
// It parses the XML rather than searching the text: a condition in a comment
// or on another element scopes nothing, an entity-encoded one still does, and
// a file MSBuild cannot load is broken rather than silently unwired.
func propsScopes(data []byte, key, path string) (bool, error) {
	doc, err := parseProps(data, path)
	if err != nil {
		return false, err
	}
	for _, imp := range doc.imports {
		if mentionsKey(imp.condition, key) {
			return true, nil
		}
	}
	return false, nil
}

// span is a byte range of a props file, its byte order mark excluded.
type span struct{ start, end int64 }

// propsImport is one Import element: where its start tag sits, and its
// unprefixed Condition attribute decoded, empty when it has none.
type propsImport struct {
	tag       span
	condition string
}

// propsDoc is what reading and editing a props file both need: its Imports
// at any depth, and where the root element's tags sit, so an edit can splice
// bytes without reserialising, and so without touching anything else in it.
type propsDoc struct {
	body      []byte
	bom       bool
	imports   []propsImport
	rootStart span
	rootEnd   span
}

const utf8BOM = "\xef\xbb\xbf"

func parseProps(data []byte, path string) (propsDoc, error) {
	body := bytes.TrimPrefix(data, []byte(utf8BOM))
	doc := propsDoc{body: body, bom: len(body) != len(data)}
	decoder := xml.NewDecoder(bytes.NewReader(body))
	depth, rooted := 0, false
	for {
		before := decoder.InputOffset()
		token, err := decoder.Token()
		if errors.Is(err, io.EOF) {
			if rooted {
				return doc, nil
			}
			err = errors.New("no root element")
		}
		if err == nil && depth == 0 {
			err = outsideRoot(token, rooted)
		}
		if err != nil {
			return propsDoc{}, fmt.Errorf("%s is not well-formed XML, so MSBuild cannot load it either: %w", path, err)
		}
		at := span{before, decoder.InputOffset()}
		switch token := token.(type) {
		case xml.StartElement:
			if depth == 0 {
				doc.rootStart = at
			}
			depth++
			rooted = true
			if token.Name.Local == "Import" {
				doc.imports = append(doc.imports, propsImport{tag: at, condition: condition(token)})
			}
		case xml.EndElement:
			depth--
			if depth == 0 {
				doc.rootEnd = at
			}
		}
	}
}

func condition(start xml.StartElement) string {
	for _, attr := range start.Attr {
		if attr.Name.Space == "" && attr.Name.Local == "Condition" {
			return attr.Value
		}
	}
	return ""
}

// outsideRoot rejects what encoding/xml lets through at the top level and an
// XML reader does not: a second root element, or text before or after the
// root. Comments, processing instructions and whitespace stay legal there.
func outsideRoot(token xml.Token, rooted bool) error {
	switch token := token.(type) {
	case xml.StartElement:
		if rooted {
			return errors.New("a second root element")
		}
	case xml.CharData:
		if len(bytes.TrimSpace(token)) > 0 {
			return errors.New("text outside the root element")
		}
	}
	return nil
}
