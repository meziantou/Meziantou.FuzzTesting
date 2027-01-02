//! Which assemblies are checked: the user code by default, with the same rules as the instrumentation of the fuzzer.

use std::collections::HashMap;
use std::fs;
use std::path::Path;

use crate::glob::is_match;
use crate::json::Json;

/// Checked only when a pattern names them: the framework, the test frameworks and the fuzzer.
const DEFAULT_EXCLUDES: [&str; 10] = [
    "System",
    "System.*",
    "Microsoft.*",
    "WindowsBase",
    "Mono.Cecil",
    "Mono.Cecil.*",
    "xunit*",
    "testhost*",
    "NuGet.*",
    "Meziantou.FuzzTesting.*",
];

/// Never checked: what the fuzzer adds to the process of the target, as its shared memory is not synchronized like the code
/// of the user, and the core of the runtime.
const ALWAYS_EXCLUDED: [&str; 7] = [
    "Meziantou.FuzzTesting.Agent",
    "Meziantou.FuzzTesting.Runtime",
    "Meziantou.FuzzTesting.Runtime.*",
    "System.Private.*",
    "System.Runtime",
    "mscorlib",
    "netstandard",
];

/// The patterns chosen by the user.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub(crate) struct Patterns {
    pub(crate) include: Vec<String>,
    pub(crate) exclude: Vec<String>,
}

/// Where an assembly comes from, according to the `.deps.json` files.
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
enum Origin {
    /// A project, or an assembly referenced by its path
    User,
    /// A package, or a part of the runtime
    Dependency,
}

/// The assemblies of a `.deps.json` file, in lower case.
type Manifest = HashMap<String, Origin>;

/// Chooses the assemblies of a process.
#[derive(Debug, Default)]
pub(crate) struct Selection {
    patterns: Patterns,
    /// The manifests of each folder that was seen. `None` when it has no manifest
    folders: HashMap<String, Option<Manifest>>,
    /// The folder where .NET is installed. It also contains the SDK, whose manifests say that it is made of projects
    runtime: Option<String>,
}

impl Selection {
    pub(crate) fn new(patterns: Patterns) -> Self {
        Self {
            patterns,
            folders: HashMap::new(),
            runtime: None,
        }
    }

    /// Whether the assembly of this file is checked.
    pub(crate) fn is_checked(&mut self, path: &str, assembly: &str) -> bool {
        let matches =
            |patterns: &[&str], name: &str| patterns.iter().any(|pattern| is_match(name, pattern));
        if matches(&ALWAYS_EXCLUDED, assembly)
            || self
                .patterns
                .exclude
                .iter()
                .any(|pattern| is_match(assembly, pattern))
        {
            return false;
        }

        let excludes: Vec<&str> = DEFAULT_EXCLUDES
            .into_iter()
            .filter(|pattern| is_match(assembly, pattern))
            .collect();
        // "System.Text.Json" or "System.*" name the excluded assemblies explicitly. "*" and "Sys*" don't
        let is_included = self.patterns.include.iter().any(|include| {
            is_match(assembly, include) && excludes.iter().all(|exclude| is_match(include, exclude))
        });
        is_included
            || (excludes.is_empty() && self.origin(path, assembly) != Some(Origin::Dependency))
    }

    /// Finds where .NET is installed, from the path of its first assembly. An application can also contain .NET.
    pub(crate) fn find_runtime(&mut self, core: &str) {
        self.runtime = core
            .replace('\\', "/")
            .rfind("/shared/Microsoft.NETCore.App/")
            .and_then(|end| core.get(..=end))
            .map(str::to_owned);
    }

    /// Where an assembly comes from, or `None` when no manifest can say it.
    fn origin(&mut self, path: &str, assembly: &str) -> Option<Origin> {
        if self
            .runtime
            .as_ref()
            .is_some_and(|runtime| path.starts_with(runtime))
        {
            return Some(Origin::Dependency);
        }

        let name = assembly.to_lowercase();
        // The assemblies of a file that contains the whole application have no folder
        let folder = path.rfind(['/', '\\']).and_then(|end| path.get(..end))?;
        let manifest = self
            .folders
            .entry(folder.to_owned())
            .or_insert_with(|| read_folder(Path::new(folder)));
        if let Some(manifest) = manifest {
            // An assembly that the manifest doesn't know is not a part of the application
            return Some(manifest.get(&name).copied().unwrap_or(Origin::Dependency));
        }

        // A package can also be loaded from the cache of the packages, or from the folder of a platform
        self.folders
            .values()
            .flatten()
            .filter_map(|manifest| manifest.get(&name).copied())
            .min()
    }
}

/// Reads all the manifests of a folder: an application can contain another one.
fn read_folder(folder: &Path) -> Option<Manifest> {
    let mut result = None;
    for entry in fs::read_dir(folder).ok()?.flatten() {
        let is_manifest = entry
            .file_name()
            .to_str()
            .is_some_and(|name| name.to_lowercase().ends_with(".deps.json"));
        if is_manifest
            && let Ok(text) = fs::read_to_string(entry.path())
            && let Some(manifest) = read_manifest(&text)
        {
            let result = result.get_or_insert_with(Manifest::new);
            for (name, origin) in manifest {
                add(result, name, origin);
            }
        }
    }

    result
}

/// When two libraries have the same file, the one of the user wins.
fn add(manifest: &mut Manifest, name: String, origin: Origin) {
    manifest
        .entry(name)
        .and_modify(|known| *known = (*known).min(origin))
        .or_insert(origin);
}

fn read_manifest(text: &str) -> Option<Manifest> {
    let root = Json::parse(text)?;
    let (libraries, targets) = (root.get("libraries")?, root.get("targets")?);
    let mut result = Manifest::new();
    for (_, target) in targets.properties() {
        for (library, content) in target.properties() {
            let kind = libraries
                .get(library)
                .and_then(|library| library.get("type"))
                .and_then(Json::text);
            let origin = match kind {
                Some("project" | "reference") => Origin::User,
                _ => Origin::Dependency,
            };
            for group in ["runtime", "runtimeTargets"] {
                for (file, _) in content.get(group).map_or(&[][..], Json::properties) {
                    let file = file.rsplit('/').next().unwrap_or(file);
                    let name = file.rsplit_once('.').map_or(file, |(name, _)| name);
                    add(&mut result, name.to_lowercase(), origin);
                }
            }
        }
    }

    Some(result)
}

#[cfg(test)]
mod tests {
    use super::*;

    const MANIFEST: &str = r#"{
        "targets": { ".NETCoreApp,Version=v11.0": {
            "My.App/1.0.0": { "dependencies": { "Package": "2.0.0" }, "runtime": { "My.App.dll": {} } },
            "Direct/1.0.0": { "runtime": { "Direct.dll": {} } },
            "Package/2.0.0": {
                "runtime": { "lib/net10.0/Package.Core.dll": { "assemblyVersion": "2.0.0.0" }, "lib/net10.0/Both.dll": {} },
                "runtimeTargets": { "runtimes/win/lib/net10.0/Package.Windows.dll": { "rid": "win" } }
            },
            "Other/1.0.0": { "runtime": { "Both.dll": {} } }
        } },
        "libraries": {
            "My.App/1.0.0": { "type": "project" },
            "Direct/1.0.0": { "type": "reference" },
            "Package/2.0.0": { "type": "package" },
            "Other/1.0.0": { "type": "project" }
        }
    }"#;

    fn selection(include: &[&str], exclude: &[&str]) -> Selection {
        let list = |patterns: &[&str]| patterns.iter().map(|text| (*text).to_owned()).collect();
        let mut selection = Selection::new(Patterns {
            include: list(include),
            exclude: list(exclude),
        });
        selection
            .folders
            .insert("/app".to_owned(), read_manifest(MANIFEST));
        selection.folders.insert("/other".to_owned(), None);
        selection
    }

    fn checked(selection: &mut Selection, folder: &str) -> Vec<&'static str> {
        [
            "My.App",
            "Direct",
            "Both",
            "Package.Core",
            "Package.Windows",
            "Unknown",
            "System.Text.Json",
            "Microsoft.Extensions.Logging",
            "xunit.v3.core",
            "System.Private.CoreLib",
            "System.Runtime",
            "Meziantou.FuzzTesting.Agent",
            "Meziantou.FuzzTesting.Engine",
        ]
        .into_iter()
        .filter(|name| selection.is_checked(&format!("{folder}/{name}.dll"), name))
        .collect()
    }

    #[test]
    fn the_projects_are_checked_by_default() {
        assert_eq!(
            checked(&mut selection(&[], &[]), "/app"),
            ["My.App", "Direct", "Both"]
        );
    }

    #[test]
    fn a_folder_without_a_manifest_uses_what_the_others_say() {
        assert_eq!(
            checked(&mut selection(&[], &[]), "/other"),
            ["My.App", "Direct", "Both", "Unknown"]
        );
        let mut alone = Selection::default();
        alone.folders.insert("/other".to_owned(), None);
        assert_eq!(
            checked(&mut alone, "/other"),
            [
                "My.App",
                "Direct",
                "Both",
                "Package.Core",
                "Package.Windows",
                "Unknown"
            ]
        );
        assert!(Selection::default().is_checked("My.App.dll", "My.App"));
    }

    #[test]
    fn include_adds_assemblies() {
        assert_eq!(
            checked(&mut selection(&["package.*"], &[]), "/app"),
            [
                "My.App",
                "Direct",
                "Both",
                "Package.Core",
                "Package.Windows"
            ]
        );
        let all = checked(&mut selection(&["*"], &[]), "/app");
        assert!(all.contains(&"Unknown"));
        assert!(!all.contains(&"System.Text.Json"), "it must be named");
        assert!(!all.contains(&"xunit.v3.core"), "it must be named");
        assert_eq!(
            checked(&mut selection(&["System.*", "Xunit*"], &[]), "/app"),
            [
                "My.App",
                "Direct",
                "Both",
                "System.Text.Json",
                "xunit.v3.core"
            ]
        );
        assert!(!checked(&mut selection(&["Sys*"], &[]), "/app").contains(&"System.Text.Json"));
    }

    #[test]
    fn what_is_installed_with_dotnet_is_not_a_part_of_the_program() {
        // These folders must not exist: the manifests of a real one would be used
        for (core, sdk, app) in [
            (
                "/no such folder/dotnet/shared/Microsoft.NETCore.App/11.0.1/System.Private.CoreLib.dll",
                "/no such folder/dotnet/sdk/11.0.101/My.App.dll",
                "/no such folder/dotnet-app/My.App.dll",
            ),
            (
                "C:\\No such folder\\dotnet\\shared\\Microsoft.NETCore.App\\11.0.1\\System.Private.CoreLib.dll",
                "C:\\No such folder\\dotnet\\sdk\\11.0.101\\My.App.dll",
                "C:\\No such folder\\App\\My.App.dll",
            ),
        ] {
            let mut selection = selection(&[], &[]);
            assert!(selection.is_checked(sdk, "My.App"));
            selection.find_runtime(core);
            assert!(!selection.is_checked(sdk, "My.App"), "{sdk}");
            assert!(selection.is_checked(app, "My.App"), "{app}");
        }
        let mut selection = selection(&["My.App"], &[]);
        selection.find_runtime("/app/System.Private.CoreLib.dll");
        assert!(selection.is_checked("/app/My.App.dll", "My.App"));
        selection
            .find_runtime("/net/shared/Microsoft.NETCore.App/11.0.1/System.Private.CoreLib.dll");
        assert!(
            selection.is_checked("/net/sdk/11.0.101/My.App.dll", "My.App"),
            "it is named"
        );
    }

    #[test]
    fn exclude_wins() {
        assert_eq!(
            checked(
                &mut selection(&["Package.*", "Direct"], &["*.Windows", "Direct"]),
                "/app"
            ),
            ["My.App", "Both", "Package.Core"]
        );
    }

    #[test]
    fn what_must_never_be_checked_is_not() {
        let all = checked(
            &mut selection(&["Meziantou.FuzzTesting.*", "System.*", "*"], &[]),
            "/app",
        );
        for name in [
            "Meziantou.FuzzTesting.Agent",
            "System.Private.CoreLib",
            "System.Runtime",
        ] {
            assert!(!all.contains(&name), "{name}");
        }
    }

    /// To find the races of the fuzzer itself.
    #[test]
    fn the_engine_is_only_checked_when_it_is_named() {
        for (include, expected) in [
            ("*", false),
            ("Meziantou.*", false),
            ("Meziantou.FuzzTesting.*", true),
            ("Meziantou.FuzzTesting.Engine", true),
        ] {
            let all = checked(&mut selection(&[include], &[]), "/app");
            assert_eq!(
                all.contains(&"Meziantou.FuzzTesting.Engine"),
                expected,
                "{include}"
            );
        }
    }

    #[test]
    fn the_user_wins_when_two_manifests_disagree() {
        for origins in [
            [Origin::User, Origin::Dependency],
            [Origin::Dependency, Origin::User],
        ] {
            let mut manifest = Manifest::new();
            for origin in origins {
                add(&mut manifest, "library".to_owned(), origin);
            }
            assert_eq!(manifest["library"], Origin::User, "{origins:?}");
        }
    }

    #[test]
    fn a_wrong_manifest_is_ignored() {
        for text in ["", "{}", "[]", "{\"targets\": {}}", "{\"targets\": 1"] {
            assert_eq!(read_manifest(text), None, "{text}");
        }
        assert_eq!(
            read_manifest(
                "{\"targets\": {\"a\": {\"b\": {\"runtime\": {\"c.dll\": {}}}}, \"d\": 1}, \"libraries\": {}}"
            ),
            Some(Manifest::from([("c".to_owned(), Origin::Dependency)]))
        );
    }
}
