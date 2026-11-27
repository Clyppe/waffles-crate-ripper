using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Waffles.CrateRipper
{
    // Export only owned presentation data: never instantiate an avatar's scripts,
    // animate its source rig, or bake skinning into an unrigged replacement mesh.
    internal sealed class AvatarFbxRigCopy : IDisposable
    {
        internal GameObject Root { get; private set; }
        internal List<string> Warnings { get; } = new List<string>();

        private Scene scene;
        private readonly Dictionary<Mesh, Mesh> meshes = new Dictionary<Mesh, Mesh>();
        private bool disposed;

        internal static AvatarFbxRigCopy Create(GameObject source)
        {
            if (!source) throw new InvalidDataException("The avatar prefab is missing.");
            var copy = new AvatarFbxRigCopy();
            try { copy.Build(source); return copy; }
            catch { copy.Dispose(); throw; }
        }

        private void Build(GameObject source)
        {
            var originals = source.GetComponentsInChildren<Transform>(true);
            var transforms = new Dictionary<Transform, Transform>();
            var skinTargets = new Dictionary<Transform, Matrix4x4>();
            var boneTargets = new Dictionary<Transform, Matrix4x4>();
            var unusedBoneTargets = new Dictionary<Transform, Matrix4x4>();
            var bones = new HashSet<Transform>();
            var skins = source.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var filters = source.GetComponentsInChildren<MeshFilter>(true);
            int meshCount = 0;
            bool weighted = false;
            Matrix4x4 sourceToRoot = Inverse(source.transform.localToWorldMatrix, source.transform, "avatar root");
            Matrix4x4 copyRootFrame = Matrix4x4.TRS(source.transform.localPosition, source.transform.localRotation, source.transform.localScale);

            foreach (var skin in skins)
            {
                if (!skin.sharedMesh) throw Error(skin.transform, "the skinned mesh is missing");
                var readable = CopyMesh(skin.sharedMesh, skin.transform);
                var bind = readable.bindposes;
                var skinBones = skin.bones;
                if (skinBones.Length == 0 || skinBones.Length != bind.Length)
                    throw Error(skin.transform, "bone and bind-pose counts do not match, or there are no bones");
                if (skin.rootBone && !IsInside(skin.rootBone, source.transform))
                    throw Error(skin.transform, "the root bone is outside the avatar prefab");
                weighted |= CheckSkin(readable, skinBones.Length, skin.transform, out var usedBones);
                Matrix4x4 rendererFrame = sourceToRoot * skin.transform.localToWorldMatrix;
                CheckFinite(rendererFrame, skin.transform, "mesh transform");
                skinTargets[skin.transform] = rendererFrame;
                for (int i = 0; i < skinBones.Length; i++)
                {
                    var bone = skinBones[i];
                    if (!bone || !IsInside(bone, source.transform))
                        throw Error(skin.transform, "bone " + i + " is missing or outside the avatar prefab");
                    Matrix4x4 candidate = rendererFrame * Inverse(bind[i], skin.transform, "bind pose " + i);
                    CheckFinite(candidate, bone, "rest transform");
                    bones.Add(bone);
                    if (!usedBones[i])
                    {
                        if (!unusedBoneTargets.ContainsKey(bone)) unusedBoneTargets.Add(bone, candidate);
                        continue;
                    }
                    if (IsReflected(copyRootFrame * candidate))
                        throw Error(bone, "mirrored joint bind poses are not supported by Unity's FBX exporter; the recovered prefab is retained");
                    if (boneTargets.TryGetValue(bone, out var previous))
                    {
                        if (!Near(previous, candidate))
                            AddWarning(Path(bone) + ": weighted meshes use different bind rest frames. The first weighted frame defines the editable joint pose; original per-mesh bind matrices and mesh data are preserved in the FBX skin clusters.");
                    }
                    else boneTargets.Add(bone, candidate);
                }
                meshCount++;
            }
            // Exporters still need valid bind arrays for unused bone slots, but
            // those slots must not override a joint's genuinely weighted rest frame.
            foreach (var bone in unusedBoneTargets)
                if (!boneTargets.ContainsKey(bone.Key)) boneTargets.Add(bone.Key, bone.Value);
            foreach (var filter in filters)
            {
                if (!filter.sharedMesh) continue;
                if (filter.GetComponent<SkinnedMeshRenderer>())
                    throw Error(filter.transform, "both a MeshFilter and SkinnedMeshRenderer occupy one node");
                meshCount++;
            }
            if (meshCount == 0) throw new InvalidDataException("This avatar has no meshes to export.");
            if (!weighted) throw new InvalidDataException("This avatar has no weighted skeleton to export.");
            foreach (var bone in bones)
            {
                var filter = bone.GetComponent<MeshFilter>();
                if (bone.GetComponent<SkinnedMeshRenderer>() || (filter && filter.sharedMesh))
                    throw Error(bone, "a skeleton bone also contains a mesh; FBX requires separate bone and mesh nodes");
            }
            if (boneTargets.TryGetValue(source.transform, out var rootPose) && !Near(rootPose, Matrix4x4.identity))
                throw Error(source.transform, "the avatar root is a bone with a conflicting bind frame");

            scene = EditorSceneManager.NewPreviewScene();
            foreach (var original in originals)
            {
                CheckFinite(Matrix4x4.TRS(original.localPosition, original.localRotation, original.localScale), original, "local transform");
                var go = new GameObject(original.name) { hideFlags = HideFlags.HideAndDontSave };
                SceneManager.MoveGameObjectToScene(go, scene);
                var target = go.transform;
                if (original != source.transform) target.SetParent(transforms[original.parent], false);
                target.localPosition = original.localPosition;
                target.localRotation = original.localRotation;
                target.localScale = original.localScale;
                go.SetActive(original.gameObject.activeSelf);
                transforms.Add(original, target);
                if (original == source.transform) Root = go;
            }

            Matrix4x4 rootFrame = Root.transform.localToWorldMatrix;
            foreach (var bone in boneTargets)
                if (IsReflected(rootFrame * bone.Value))
                    throw Error(bone.Key, "mirrored joint bind poses (including a reflected root or ancestor) are not supported by Unity's FBX exporter; the recovered prefab is retained");
            // Parents are visited first. Helpers keep their authored local TRS;
            // weighted joints use the shared rest frame, not a runtime pose.
            // Keep each mesh's original bind array: FBX clusters store their own
            // link bind matrix, so legitimate eye/garment bind offsets survive
            // without baking positions, changing weights, or rewriting morphs.
            // A renderer under a joint keeps its mesh coordinate frame while
            // the surrounding skeleton is restored, so its bind poses remain valid.
            foreach (var original in originals)
            {
                if (original == source.transform) continue;
                Matrix4x4 frame;
                if (!boneTargets.TryGetValue(original, out frame) && !skinTargets.TryGetValue(original, out frame)) continue;
                var target = transforms[original];
                Matrix4x4 local = Inverse(target.parent.localToWorldMatrix, original, "rest parent") * rootFrame * frame;
                SetLocal(target, local, original, boneTargets.ContainsKey(original));
            }

            foreach (var skin in skins)
            {
                var target = transforms[skin.transform].gameObject.AddComponent<SkinnedMeshRenderer>();
                target.sharedMesh = CopyMesh(skin.sharedMesh, skin.transform);
                target.sharedMaterials = skin.sharedMaterials;
                var mapped = new Transform[skin.bones.Length];
                for (int i = 0; i < mapped.Length; i++) mapped[i] = transforms[skin.bones[i]];
                target.bones = mapped;
                target.rootBone = skin.rootBone ? transforms[skin.rootBone] : null;
                target.enabled = skin.enabled;
                target.localBounds = skin.localBounds;
                target.quality = skin.quality;
                for (int i = 0; i < target.sharedMesh.blendShapeCount; i++)
                    target.SetBlendShapeWeight(i, skin.GetBlendShapeWeight(i));
            }
            foreach (var filter in filters)
            {
                if (!filter.sharedMesh) continue;
                var go = transforms[filter.transform].gameObject;
                go.AddComponent<MeshFilter>().sharedMesh = CopyMesh(filter.sharedMesh, filter.transform);
                var renderer = filter.GetComponent<MeshRenderer>();
                if (!renderer) continue;
                var target = go.AddComponent<MeshRenderer>();
                target.sharedMaterials = renderer.sharedMaterials;
                target.enabled = renderer.enabled;
            }
        }

        private Mesh CopyMesh(Mesh source, Transform owner)
        {
            if (meshes.TryGetValue(source, out var existing)) return existing;
            var mesh = Object.Instantiate(source);
            meshes.Add(source, mesh);
            mesh.name = source.name;
            mesh.hideFlags = HideFlags.HideAndDontSave;
            if (!mesh.isReadable)
            {
                // Editor-loaded meshes retain their serialized CPU buffers.
                // Unlock only this owned, unsaved clone; never reimport or
                // change the source asset's Read/Write setting.
                using (var serialized = new SerializedObject(mesh))
                {
                    var readable = serialized.FindProperty("m_IsReadable");
                    if (readable == null) throw Error(owner, "the owned mesh clone cannot enable Read/Write access");
                    readable.boolValue = true;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
                if (!mesh.isReadable) throw Error(owner, "the owned mesh clone is still unreadable");
            }
            var vertices = mesh.vertices;
            if (vertices.Length == 0) throw Error(owner, "the mesh has no vertices");
            foreach (var vertex in vertices)
                if (!Finite(vertex.x) || !Finite(vertex.y) || !Finite(vertex.z))
                    throw Error(owner, "the mesh contains non-finite vertex coordinates");
            CheckBlendWelding(mesh, vertices, owner);
            return mesh;
        }

        private bool CheckSkin(Mesh mesh, int boneCount, Transform owner, out bool[] usedBones)
        {
            usedBones = new bool[boneCount];
            using (var counts = mesh.GetBonesPerVertex())
            using (var weights = mesh.GetAllBoneWeights())
            {
                if (counts.Length != mesh.vertexCount) throw Error(owner, "skin influence counts do not match the mesh vertices");
                var offsets = new int[counts.Length + 1];
                for (int i = 0; i < counts.Length; i++) offsets[i + 1] = checked(offsets[i] + counts[i]);
                if (offsets[counts.Length] != weights.Length) throw Error(owner, "skin influence data is incomplete");
                foreach (var weight in weights)
                {
                    if (!Finite(weight.weight) || weight.weight <= 0 || weight.boneIndex < 0 || weight.boneIndex >= boneCount)
                        throw Error(owner, "skin influences contain invalid weights or bone indices");
                    usedBones[weight.boneIndex] = true;
                }
                var vertices = mesh.vertices;
                var first = new Dictionary<Vector3, int>();
                for (int v = 0; v < vertices.Length; v++)
                {
                    if (!first.TryGetValue(vertices[v], out int prior)) { first.Add(vertices[v], v); continue; }
                    bool same = counts[v] == counts[prior];
                    for (int i = offsets[v]; same && i < offsets[v + 1]; i++)
                    {
                        bool found = false;
                        for (int j = offsets[prior]; j < offsets[prior + 1]; j++)
                            if (weights[i].boneIndex == weights[j].boneIndex && weights[i].weight == weights[j].weight) { found = true; break; }
                        same = found;
                    }
                    if (same) continue;
                    AddWarning(Path(owner) + ": coincident vertices have different bone weights. Unity's FBX exporter welds these positions and may change their deformation; the source prefab is unchanged.");
                    break;
                }
                return weights.Length != 0;
            }
        }

        private void CheckBlendWelding(Mesh mesh, Vector3[] vertices, Transform owner)
        {
            if (mesh.blendShapeCount == 0) return;
            var first = new Dictionary<Vector3, int>();
            var pairs = new List<KeyValuePair<int, int>>();
            for (int i = 0; i < vertices.Length; i++)
                if (first.TryGetValue(vertices[i], out int prior)) pairs.Add(new KeyValuePair<int, int>(prior, i));
                else first.Add(vertices[i], i);
            if (pairs.Count == 0) return;
            var delta = new Vector3[vertices.Length];
            for (int shape = 0; shape < mesh.blendShapeCount; shape++)
                for (int frame = 0; frame < mesh.GetBlendShapeFrameCount(shape); frame++)
                {
                    mesh.GetBlendShapeFrameVertices(shape, frame, delta, null, null);
                    foreach (var pair in pairs)
                        if (!delta[pair.Key].Equals(delta[pair.Value]))
                        {
                            AddWarning(Path(owner) + ": coincident vertices have different blend-shape position deltas. Unity's FBX exporter welds these positions and may change that expression; the source prefab is unchanged.");
                            return;
                        }
                }
        }

        private void AddWarning(string warning) { if (!Warnings.Contains(warning)) Warnings.Add(warning); }

        private static void SetLocal(Transform target, Matrix4x4 matrix, Transform original, bool isBone)
        {
            CheckFinite(matrix, original, "local rest transform");
            Vector3 x = matrix.GetColumn(0), y = matrix.GetColumn(1), z = matrix.GetColumn(2);
            var scale = new Vector3(x.magnitude, y.magnitude, z.magnitude);
            if (scale.x <= 1e-12f || scale.y <= 1e-12f || scale.z <= 1e-12f)
                throw Error(original, "the rest transform has zero scale");
            x /= scale.x; y /= scale.y; z /= scale.z;
            if (Mathf.Abs(Vector3.Dot(x, y)) > 0.001f || Mathf.Abs(Vector3.Dot(x, z)) > 0.001f || Mathf.Abs(Vector3.Dot(y, z)) > 0.001f)
                throw Error(original, "the rest transform contains shear and cannot be represented by an FBX joint TRS");
            if (Vector3.Dot(Vector3.Cross(x, y), z) < 0)
            {
                // The official exporter drops the reflection sign while
                // decomposing a joint bind pose. A successful file in this
                // case can still contain severely distorted skinning.
                if (isBone) throw Error(original, "mirrored joint bind poses (negative bone scale) are not supported by Unity's FBX exporter; the recovered prefab is retained");
                scale.x = -scale.x; x = -x;
            }
            Vector3 position = matrix.GetColumn(3);
            Quaternion rotation = Quaternion.LookRotation(z, y);
            if (!Near(matrix, Matrix4x4.TRS(position, rotation, scale)))
                throw Error(original, "the rest transform cannot be decomposed without changing the rig");
            target.localPosition = position;
            target.localRotation = rotation;
            target.localScale = scale;
        }

        private static Matrix4x4 Inverse(Matrix4x4 matrix, Transform owner, string description)
        {
            CheckFinite(matrix, owner, description);
            Vector3 x = matrix.GetColumn(0), y = matrix.GetColumn(1), z = matrix.GetColumn(2);
            float volume = x.magnitude * y.magnitude * z.magnitude;
            float determinant = Vector3.Dot(Vector3.Cross(x, y), z);
            if (!Finite(volume) || volume <= 0 || Mathf.Abs(determinant / volume) < 1e-6f)
                throw Error(owner, description + " is singular");
            var inverse = matrix.inverse;
            CheckFinite(inverse, owner, description + " inverse");
            return inverse;
        }

        private static void CheckFinite(Matrix4x4 matrix, Transform owner, string description)
        {
            for (int i = 0; i < 16; i++)
                if (!Finite(matrix[i])) throw Error(owner, description + " contains non-finite values");
            if (Mathf.Abs(matrix.m30) > 1e-5f || Mathf.Abs(matrix.m31) > 1e-5f || Mathf.Abs(matrix.m32) > 1e-5f || Mathf.Abs(matrix.m33 - 1) > 1e-5f)
                throw Error(owner, description + " is not an affine transform");
        }

        private static bool Near(Matrix4x4 a, Matrix4x4 b)
        {
            for (int i = 0; i < 16; i++)
                if (Mathf.Abs(a[i] - b[i]) > 0.0001f * Mathf.Max(1, Mathf.Max(Mathf.Abs(a[i]), Mathf.Abs(b[i])))) return false;
            return true;
        }

        private static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        private static bool IsReflected(Matrix4x4 matrix)
        {
            Vector3 x = matrix.GetColumn(0), y = matrix.GetColumn(1), z = matrix.GetColumn(2);
            return Vector3.Dot(Vector3.Cross(x.normalized, y.normalized), z.normalized) < 0;
        }
        private static bool IsInside(Transform node, Transform root) { return node == root || node.IsChildOf(root); }
        private static InvalidDataException Error(Transform owner, string problem) { return new InvalidDataException("Cannot export avatar rig at '" + Path(owner) + "': " + problem + "."); }
        private static string Path(Transform node)
        {
            var names = new List<string>();
            for (var current = node; current; current = current.parent) names.Add(current.name);
            names.Reverse();
            return string.Join("/", names);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try { if (Root) Object.DestroyImmediate(Root); }
            finally
            {
                try { foreach (var mesh in meshes.Values) if (mesh) Object.DestroyImmediate(mesh); }
                finally
                {
                    meshes.Clear();
                    Root = null;
                    if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
                }
            }
        }
    }
}
