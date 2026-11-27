using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Waffles.CrateRipper;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAILED: " + name);
    checks++;
    Console.WriteLine("PASS " + name);
}
AvatarFbxSource Source(string name, string path) => new AvatarFbxSource { Name = name, RelativePrefab = path };
string Describe(IEnumerable<AvatarFbxSource> sources) => JsonConvert.SerializeObject(sources);
const string JayPath = "Jay/_BoneWorks/Prefabs/Characters/Player/Jimmie/char_jimmy_V5.prefab";

// This is the six-entry shape in the user's existing aggregate report. The
// recovered prefab and user reports are never opened or changed by this test.
var legacy = Enumerable.Range(0, 3).SelectMany(_ => new[] {
    Source("Jay", JayPath), Source("char_jimmy_V5", JayPath)
}).ToList();
var normalized = AvatarFbxSourceIdentity.Deduplicate(legacy);
Check(normalized.Count == 1, "Legacy six-alias Jay report collapses to one prefab identity");
Check(normalized[0].Name == "Jay", "Friendly Jay crate title wins over the internal char_jimmy_V5 filename");
Check(normalized[0].RelativePrefab == JayPath, "Deduplication preserves the actual recovered prefab path");
Check(legacy.Count == 6 && legacy[1].Name == "char_jimmy_V5", "Original caller metadata is not mutated while normalizing");
Check(Describe(normalized) == Describe(AvatarFbxSourceIdentity.Deduplicate(legacy.AsEnumerable().Reverse())), "Legacy alias enumeration order cannot choose a different export name");

var specific = new[] { Source("Jay", JayPath) };
var sdkFallback = new[] { Source("char_jimmy_V5", JayPath) };
var discovered = AvatarFbxSourceIdentity.MergePreferred(new IEnumerable<AvatarFbxSource>[] { specific, legacy, sdkFallback });
Check(discovered.Count == 1 && discovered[0].Name == "Jay", "Specific saved report wins over aggregate and SDK discovery groups");
var preferred = AvatarFbxSourceIdentity.MergePreferred(new[] {
    new[] { Source("Original crate title", JayPath) }, new[] { Source("Different aggregate title", JayPath) }, sdkFallback
});
Check(preferred.Single().Name == "Original crate title", "Metadata from a more specific report cannot be renamed by a parent aggregate report");
Check(AvatarFbxSourceIdentity.MergePreferred(new[] { sdkFallback }).Single().Name == "char_jimmy_V5", "SDK-only discovery still provides a usable fallback when no saved crate identity exists");
Check(AvatarFbxSourceIdentity.Deduplicate(legacy).Single().Name == "Jay", "An old aggregate report can recover its friendly name even without a nested report");

var plannerWarnings = new List<string>();
var jobs = AvatarFbxPlanning.Plan(discovered, "Assets/Ripped Crates", null, plannerWarnings);
Check(jobs.Count == 1 && jobs[0].OutputFbxPath == "Assets/Ripped Crates/FBX/Jay.fbx", "Deduplicated report plans exactly one correctly named Jay FBX");
Check(plannerWarnings.Count == 0, "Normal rediscovery no longer emits misleading duplicate 'Exported once' warnings");

string originalJson = Describe(discovered);
int originalLength = originalJson.Length;
for (int i = 0; i < 100; i++)
{
    var reread = JsonConvert.DeserializeObject<List<AvatarFbxSource>>(Describe(discovered));
    discovered = AvatarFbxSourceIdentity.MergePreferred(new IEnumerable<AvatarFbxSource>[] { specific, reread, sdkFallback });
    if (discovered.Count != 1 || discovered[0].Name != "Jay" || Describe(discovered) != originalJson)
        throw new Exception("Metadata grew or changed during repeated discovery at cycle " + i);
}
Check(Describe(discovered).Length == originalLength, "One hundred self-report and nested-report reload cycles keep metadata size constant");
Check(discovered.Count == 1 && discovered[0].Name == "Jay", "Repeated failed-export retries retain one friendly identity without accumulating aliases");

var slashInput = Source("Jay", JayPath.Replace('/', '\\'));
normalized = AvatarFbxSourceIdentity.Deduplicate(new[] { Source("char_jimmy_V5", JayPath.ToUpperInvariant()), slashInput });
Check(normalized.Count == 1 && normalized[0].Name == "Jay", "Case and separator variants share a single prefab identity");
Check(normalized[0].RelativePrefab == JayPath, "Selected friendly metadata uses normalized Unity separators");
Check(slashInput.RelativePrefab.Contains('\\'), "Path normalization leaves the caller's original descriptor intact");

normalized = AvatarFbxSourceIdentity.Deduplicate(new[] {
    Source("Jay", "A/Actor.prefab"), Source("Jay", "B/Actor.prefab")
});
Check(normalized.Count == 2, "Different prefab paths are not collapsed because they share a friendly title or filename");
jobs = AvatarFbxPlanning.Plan(normalized, "Assets/Recovered", null, new List<string>());
Check(jobs.Count == 2 && jobs.Select(job => job.OutputFbxPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 2,
    "Legitimate different avatars still receive separate uniquely named FBX files");

normalized = AvatarFbxSourceIdentity.Deduplicate(new[] {
    Source("Actor", "Actor.prefab"), Source("", "Actor.prefab"), Source(null, "Actor.prefab")
});
Check(normalized.Single().Name == "Actor", "A nonempty internal filename fallback is preferred over an empty title");
normalized = AvatarFbxSourceIdentity.Deduplicate(new[] {
    Source("Zulu friendly", "Actor.prefab"), Source("Alpha friendly", "Actor.prefab"), Source("Actor", "Actor.prefab")
});
Check(normalized.Single().Name == "Alpha friendly", "Multiple friendly aliases choose a stable ordinal title within one report");

Check(AvatarFbxSourceIdentity.Deduplicate(null).Count == 0, "Missing source metadata remains an empty selection");
Check(AvatarFbxSourceIdentity.Deduplicate(new AvatarFbxSource[] { null }).Count == 0, "Null legacy descriptors do not break discovery");
Check(AvatarFbxSourceIdentity.MergePreferred(null).Count == 0, "Missing report groups do not trigger broad prefab discovery");
Check(AvatarFbxSourceIdentity.MergePreferred(new IEnumerable<AvatarFbxSource>[] { null, specific }).Count == 1,
    "A null report group does not discard a later valid identity");
var invalid = AvatarFbxSourceIdentity.Deduplicate(new[] {
    Source("Unsafe", "../Actor.prefab"), Source("Unsafe", "..\\Actor.prefab"), Source("Missing", null)
});
Check(invalid.Count == 2 && invalid.Any(source => source.RelativePrefab == "../Actor.prefab"),
    "Identity cleanup does not sanitize traversal into a valid but different avatar path");
plannerWarnings.Clear();
Check(AvatarFbxPlanning.Plan(invalid, "Assets/Recovered", null, plannerWarnings).Count == 0 && plannerWarnings.Count == 2,
    "The existing planner still rejects malformed identities after deduplication");
Check(AvatarFbxSourceIdentity.Deduplicate(new[] { Source("Odd", "Bad\0Name.prefab") }).Count == 1,
    "Malformed path text cannot throw while choosing a title before planner validation");
Console.WriteLine("PASS " + checks + " source-linked avatar identity checks");
