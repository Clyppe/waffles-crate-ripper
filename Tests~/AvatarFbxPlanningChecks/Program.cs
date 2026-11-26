using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Waffles.CrateRipper;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAILED: " + name);
    checks++;
    Console.WriteLine("PASS " + name);
}
void Throws<T>(Action operation, string name) where T : Exception
{
    bool matched = false;
    try { operation(); }
    catch (T) { matched = true; }
    Check(matched, name);
}
AvatarFbxSource Source(string name, string path) => new AvatarFbxSource { Name = name, RelativePrefab = path };
List<AvatarFbxJob> Plan(IEnumerable<AvatarFbxSource> sources, IEnumerable<string> occupied = null,
    List<string> warnings = null, string folder = "Assets/Recovered")
    => AvatarFbxPlanning.Plan(sources, folder, occupied, warnings ?? new List<string>());
string Describe(IEnumerable<AvatarFbxJob> jobs) => string.Join("\n", jobs.Select(j => j.PrefabAssetPath + " => " + j.OutputFbxPath));

var selected = Source("Actor", "Prefabs/Actor.prefab");
var jobs = Plan(new[] { selected });
Check(jobs.Count == 1, "A selected avatar root produces exactly one export job");
Check(jobs[0].PrefabAssetPath == "Assets/Recovered/Prefabs/Actor.prefab", "Selected root is resolved under the recovered output tree");
Check(jobs[0].OutputFbxPath == "Assets/Recovered/FBX/Actor.fbx", "Avatar FBX output has the expected named FBX subfolder");
var rootFolderJobs = Plan(new[] { Source("Actor", "Actor.prefab") }, folder: "Assets");
Check(rootFolderJobs.Count == 1 && rootFolderJobs[0].PrefabAssetPath == "Assets/Actor.prefab", "Explicit root-level prefab selection resolves directly under Assets");
Check(rootFolderJobs[0].OutputFbxPath == "Assets/FBX/Actor.fbx", "Explicit root-level prefab export stays inside Assets/FBX");
Check(selected.RelativePrefab == "Prefabs/Actor.prefab" && selected.Name == "Actor", "Planning does not mutate the caller's root descriptor");
Check(!jobs.Any(job => job.PrefabAssetPath.Contains("Prop") || job.PrefabAssetPath.Contains("Preview")), "Unrequested props and preview dependencies are never discovered or exported by the planner");

jobs = Plan(new[] { Source("Project avatar", "Assets/People/Actor.prefab"), Source("Package avatar", "Packages/com.example/Actor.prefab") });
Check(jobs.Any(j => j.PrefabAssetPath == "Assets/Recovered/Assets/People/Actor.prefab"), "ProjectSource Assets prefix remains part of the recovered relative tree");
Check(jobs.Any(j => j.PrefabAssetPath == "Assets/Recovered/Packages/com.example/Actor.prefab"), "ProjectSource Packages prefix remains part of the recovered relative tree");
jobs = Plan(new[] { Source("Actor", "Prefabs\\Actor.PREFAB") }, folder: "Assets\\Recovered\\");
Check(jobs.Single().PrefabAssetPath == "Assets/Recovered/Prefabs/Actor.PREFAB", "Path separators normalize without changing asset filename case");

foreach (string invalid in new[] { null, "", "../Actor.prefab", "A/../Actor.prefab", "A/./Actor.prefab", "A//Actor.prefab", "/Actor.prefab", "\\server\\Actor.prefab", "C:/Actor.prefab", "C:Actor.prefab", "A/Actor.prefab:payload", "Actor.unity", "Actor.fbx", "Actor.prefab.meta", "A/.. /Actor.prefab", "A./Actor.prefab", "A /Actor.prefab", "A/Actor?.prefab", "A/Actor\0.prefab" })
{
    var warnings = new List<string>();
    jobs = Plan(new[] { Source("Invalid", invalid), selected }, warnings: warnings);
    Check(jobs.Count == 1 && jobs[0].PrefabAssetPath.EndsWith("/Prefabs/Actor.prefab") && warnings.Count == 1,
        "Unsafe/non-prefab root is skipped without losing a valid avatar: " + (invalid ?? "(null)"));
}
var nullWarnings = new List<string>();
jobs = Plan(new AvatarFbxSource[] { null, selected }, warnings: nullWarnings);
Check(jobs.Count == 1 && nullWarnings.Count == 1, "A null descriptor is reported without blocking other avatars");
Check(Plan(null).Count == 0, "An empty avatar selection never falls back to all recovered prefabs");

foreach (string invalid in new[] { null, "", "Packages/Recovered", "Assets/../Outside", "Assets/A//B", "Assets/A/./B", "/Assets/Recovered", "C:/Assets/Recovered", "Assets/A:stream", "Assets/A ", "Assets/A." })
    Throws<ArgumentException>(() => Plan(new[] { selected }, folder: invalid), "Invalid output scope is rejected before planning: " + (invalid ?? "(null)"));
Throws<ArgumentNullException>(() => AvatarFbxPlanning.Plan(new[] { selected }, "Assets/Recovered", null, null), "A missing warning sink is rejected explicitly");

var aliasWarnings = new List<string>();
jobs = Plan(new[] { Source("Zulu alias", "Actor.prefab"), Source("Alpha alias", "Actor.prefab"), Source("Alpha alias", "actor.prefab") }, warnings: aliasWarnings);
Check(jobs.Count == 1, "Same prefab aliases and case variants export one rig");
Check(jobs[0].OutputFbxPath.EndsWith("/Alpha alias.fbx"), "Conflicting alias titles choose the first stable path/title order");
Check(aliasWarnings.Any(w => w.Contains("Zulu alias") && w.Contains("Exported once")), "Conflicting alias titles are disclosed in the warning report");
Check(Plan(new[] { Source("Actor", "A.prefab"), Source("actor", "a.prefab") }).Count == 1, "Case-only aliases are deduplicated by prefab identity");

var collisionSources = new[] { Source("Actor", "A.prefab"), Source("actor", "B.prefab"), Source("Actor", "C.prefab") };
jobs = Plan(collisionSources);
Check(jobs.Count == 3 && jobs.Select(j => j.OutputFbxPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 3, "Different rigs sharing a case-insensitive title receive distinct outputs");
Check(jobs[0].OutputFbxPath.EndsWith("/Actor.fbx") && jobs[1].OutputFbxPath.EndsWith("/actor (2).fbx") && jobs[2].OutputFbxPath.EndsWith("/Actor (3).fbx"), "Same-title suffixes are stable and start at two");
Check(Describe(jobs) == Describe(Plan(collisionSources.Reverse())), "Discovery enumeration order cannot change planned filenames");
jobs = Plan(new[] { Source("A/B", "A.prefab"), Source("A:B", "B.prefab") });
Check(jobs[0].OutputFbxPath.EndsWith("/A_B.fbx") && jobs[1].OutputFbxPath.EndsWith("/A_B (2).fbx"), "Names that collide after sanitation still receive unique outputs");

jobs = Plan(new[] { Source("CON", "A.prefab"), Source("LPT1.txt", "B.prefab"), Source(" .. ", "C.prefab"), Source("キャラクター", "D.prefab"), Source(new string('a', 200), "E.prefab") });
Check(jobs[0].OutputFbxPath.EndsWith("/_CON.fbx") && jobs[1].OutputFbxPath.EndsWith("/_LPT1.txt.fbx"), "Windows device names remain safe as FBX filenames");
Check(jobs[2].OutputFbxPath.EndsWith("/Unnamed crate.fbx"), "Blank or punctuation-only titles receive a usable fallback name");
Check(jobs[3].OutputFbxPath.EndsWith("/キャラクター.fbx"), "Valid Unicode avatar titles are preserved");
Check(Path.GetFileNameWithoutExtension(jobs[4].OutputFbxPath).Length == 100, "Long avatar filenames use the existing bounded crate naming policy");

jobs = Plan(new[] { selected }, new[] { "Assets/Recovered/FBX/Actor.fbx", "Assets/Recovered/FBX/actor (2).FBX.META" });
Check(jobs.Single().OutputFbxPath.EndsWith("/Actor (3).fbx"), "Existing FBX and orphan meta files both reserve their names case-insensitively");
jobs = Plan(new[] { selected }, new[] { Path.GetFullPath("Assets/Recovered/FBX/Actor.fbx") + ".meta" });
Check(jobs.Single().OutputFbxPath.EndsWith("/Actor (2).fbx"), "Absolute filesystem occupancy matches the equivalent Unity asset path");
Check(Plan(new[] { selected }, new[] { "Actor.fbx.meta" }).Single().OutputFbxPath.EndsWith("/Actor (2).fbx"), "Basename-only occupancy is scoped to the destination FBX folder");
Check(Plan(new[] { selected }, new[] { "Assets/Elsewhere/Actor.fbx", "Assets/Recovered/FBX/Actor.png.meta" }).Single().OutputFbxPath.EndsWith("/Actor.fbx"), "Unrelated folders and non-FBX metadata do not reserve destination names");
var malformedOccupancyWarnings = new List<string>();
jobs = Plan(new[] { selected }, new[] { "Bad\0Name.fbx" }, malformedOccupancyWarnings);
Check(jobs.Count == 1 && malformedOccupancyWarnings.Count == 1, "Malformed occupied paths are reported instead of preventing valid exports");

string noIoFolder = "Assets/__AvatarFbxPlanning_" + Guid.NewGuid().ToString("N");
Check(!Directory.Exists(noIoFolder), "No-I/O fixture starts without an output directory");
Plan(new[] { selected }, folder: noIoFolder);
Check(!Directory.Exists(noIoFolder), "Planning creates no files or directories and does not import assets");
Console.WriteLine("PASS " + checks + " source-linked avatar FBX planning checks");
