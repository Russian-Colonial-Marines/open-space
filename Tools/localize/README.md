# Check the Russian Fluent locale

Use Python 3.11 or newer from the repository root:

```sh
git submodule sync RobustToolbox
git submodule update --init RobustToolbox
python3 -m pip install -r Tools/localize/requirements.txt
python3 -m unittest discover -s Tools/localize -p 'test_*.py'
python3 Tools/localize/check_locale.py --require-complete --require-prototype-names --require-prototype-descriptions
```

The validator uses the pinned **English** engine files for Russian overrides
under `Resources/Locale/ru-RU/_Engine`. If those engine locale files have already
been obtained elsewhere, `--engine-root <path-to-engine-en-US>` can use that copy.

`en-US` defines IDs, value/attribute presence, variables, relative file paths and
selector contracts. Preserve source selectors and their default and explicit
numeric variants. Russian can add plural variants or selectors for grammatical
agreement, and it should replace English-only article and pluralization
functions with natural wording. Keep non-grammar function names and arguments
intact.

An entity's plain name, description or editor suffix can come from its YAML
prototype (including inheritance). Add the Russian override in `ru-RU` without
copying that English text into Fluent. The validator verifies the prototype and
the specific YAML field. YAML-backed fields are reported separately and are not
valid targets for Fluent references from other messages.

When a new custom formatter is registered in the game and used in FTL,
update its validator contract and tests alongside it.

CI runs the validator and its regression tests when content locales, prototypes,
the RobustToolbox pin, or the validation tools change. CI requires Russian
display names and descriptions for concrete entities, even when their English
fields come from YAML. Explicit empty strings do not count as translations of
nonempty display fields. Abstract prototypes with a YAML display field may own
a shared Russian translation, but they are not required to have one. Use
`--prototype-name-report <path>` to list missing names by prototype ID and key.

Other missing Russian fields are reported but do not fail CI on coverage alone.
Use `--require-complete` to require coverage of all English Fluent fields and
`--missing-report <path>` to list missing fields.

Fluent references must resolve in the same locale and Russian references must
not form a cycle. Exact unresolved references inherited from English are recorded
in `legacy-english-references.txt` and reported separately. Remove an entry when
the underlying reference is fixed.

These are static checks. For new runtime functions, also exercise the affected
message in both language bundles, including English fallback from Russian.
