using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;

namespace Faolan.Core.Rdb.Assets
{
	/// <summary>
	///     A minimal binary-glTF (.glb) writer for decoded RenderMesh sub-meshes, in the format the browser viewer
	///     loads directly. It emits one glTF mesh with one primitive per sub-mesh, each primitive carrying POSITION,
	///     NORMAL and TEXCOORD_0 where present, plus a u32 index buffer.
	/// </summary>
	/// <remarks>
	///     A .glb is a 12-byte header followed by a JSON chunk and a BIN chunk; all accessor data is packed into the
	///     single BIN buffer.
	/// </remarks>
	public static class GlbWriter
	{
		private const int ArrayBuffer = 34962, ElementArrayBuffer = 34963; // bufferView targets

		private const int Float = 5126, UInt = 5125, UByte = 5121; // glTF componentTypes
		private const uint ChunkBin = 0x004E4942; // "BIN\0"
		private const uint ChunkJson = 0x4E4F534A; // "JSON"
		private const uint GlbMagic = 0x46546C67; // "glTF"

		/// <summary>
		///     Writes the sub-meshes as a .glb.
		/// </summary>
		/// <param name="baseColorPng">
		///     A fallback diffuse for sub-meshes that carry no <see cref="RenderMeshReader.SubMesh.BaseColorPng" /> of
		///     their own. Each distinct PNG becomes its own glTF material and texture, so a body and a head, or a
		///     multi-material prop, texture independently.
		/// </param>
		/// <param name="skeleton">
		///     When supplied and every sub-mesh carries skin influences, the mesh is written as a glTF skin: a node per
		///     bone whose TRS is the bone's local rotation and translation, parented per the hierarchy, a skin with
		///     inverseBindMatrices, and JOINTS_0/WEIGHTS_0 on each primitive. The bone bind-pose world and the mesh
		///     bind-pose vertices share one frame, so at rest the skinned mesh is pixel-identical to the static mesh
		///     while being posable.
		/// </param>
		public static byte[] Build(IReadOnlyList<RenderMeshReader.SubMesh> subs, byte[]? baseColorPng = null, IReadOnlyList<SkeletonReader.Bone>? skeleton = null)
		{
			var skinned = skeleton is { Count: > 0 } && subs.Count > 0 && subs.All(s => s.IsSkinned);
			// Map a skeleton bone name to its index, so a sub-mesh's local bone-palette name resolves to the real joint.
			var boneIndexByName = skinned
				? skeleton!.Select((b, i) => (b.Name, i)).GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First().i)
				: null;
			var bin = new MemoryStream();
			var bufferViews = new List<object>();
			var accessors = new List<object>();
			var primitives = new List<object>();

			// Material 0 is the untextured default; each distinct (baseColor PNG, normal PNG, alpha-mode) triple gets its
			// own material. PNGs (base + normal) are embedded once each and shared between materials that reuse them.
			var materialKeys = new List<(byte[] Base, byte[]? Normal, RenderMeshReader.AlphaMode Alpha)>();
			var materialOf = new Dictionary<(byte[], byte[]?, RenderMeshReader.AlphaMode), int>();

			var subNormals = SmoothNormals(subs);
			for (var si = 0; si < subs.Count; si++)
			{
				var sub = subs[si];
				var idxAcc = AddAccessor(bin, bufferViews, accessors, ElementArrayBuffer, UInt, sub.Indices.Length, "SCALAR", w =>
				{
					foreach (var i in sub.Indices)
						WriteU32(w, (uint)i);
				});

				var attributes = new Dictionary<string, int>
				{
					["POSITION"] = AddAccessor(bin, bufferViews, accessors, ArrayBuffer, Float, sub.VertexCount, "VEC3", w =>
					{
						foreach (var f in sub.Positions)
							WriteF32(w, f);
					}, Bounds(sub.Positions, 3))
				};

				// Skinned character meshes keep their authored normals (see SmoothNormals); everything else gets smooth
				// normals welded by position, because a browser's computeVertexNormals() facets a mesh split at every
				// UV-island seam and welding re-fuses those seam-split vertices so curvature shades continuously.
				var normals = subNormals[si];
				attributes["NORMAL"] = AddAccessor(bin, bufferViews, accessors, ArrayBuffer, Float, sub.VertexCount, "VEC3", w =>
				{
					foreach (var f in normals)
						WriteF32(w, f);
				});

				if (sub.Uvs != null)
				{
					attributes["TEXCOORD_0"] = AddAccessor(bin, bufferViews, accessors, ArrayBuffer, Float, sub.VertexCount, "VEC2", w =>
					{
						foreach (var f in sub.Uvs)
							WriteF32(w, f);
					});
				}

				if (skinned)
				{
					// JOINTS_0 is UNSIGNED_BYTE VEC4 (71 bones, under 256); WEIGHTS_0 is FLOAT VEC4, renormalised so the
					// four influences sum to 1. The /255 weights sum to roughly 1 already, but a degenerate all-zero
					// vertex would make a renderer divide by zero, so it is forced to a single full weight on joint 0.
					var bones = sub.BlendBones!;
					var wts = sub.BlendWeights!;
					var palette = sub.BonePalette!;
					// Resolve each local palette index to a real skeleton joint via the bone name; an unknown name falls
					// back to joint 0.
					var local2joint = palette
						.Select(n => n != null && boneIndexByName!.TryGetValue(n, out var ji)
							? ji
							: 0)
						.ToArray();
					attributes["JOINTS_0"] = AddAccessor(bin, bufferViews, accessors, ArrayBuffer, UByte, sub.VertexCount, "VEC4", w =>
					{
						foreach (var b in bones)
						{
							w.WriteByte((byte)(b >= 0 && b < local2joint.Length
								? local2joint[b]
								: 0));
						}
					});
					attributes["WEIGHTS_0"] = AddAccessor(bin, bufferViews, accessors, ArrayBuffer, Float, sub.VertexCount, "VEC4", w =>
					{
						for (var i = 0; i < sub.VertexCount; i++)
						{
							float w0 = wts[i * 4], w1 = wts[i * 4 + 1], w2 = wts[i * 4 + 2], w3 = wts[i * 4 + 3];
							var sum = w0 + w1 + w2 + w3;
							if (sum <= 1e-6f)
							{
								WriteF32(w, 1f);
								WriteF32(w, 0f);
								WriteF32(w, 0f);
								WriteF32(w, 0f);
							}
							else
							{
								WriteF32(w, w0 / sum);
								WriteF32(w, w1 / sum);
								WriteF32(w, w2 / sum);
								WriteF32(w, w3 / sum);
							}
						}
					});
				}

				var png = sub.BaseColorPng ?? baseColorPng;
				var material = 0;
				if (png is { Length: > 0 } && sub.Uvs != null)
				{
					var key = (png, sub.NormalPng, sub.Alpha);
					if (!materialOf.TryGetValue(key, out material))
					{
						materialKeys.Add(key);
						material = materialKeys.Count; // 0 = default, textured materials start at 1
						materialOf[key] = material;
					}
				}

				primitives.Add(new Dictionary<string, object>
				{
					["attributes"] = attributes,
					["indices"] = idxAcc,
					["material"] = material,
					["mode"] = 4 // TRIANGLES
				});
			}

			// Embed each distinct diffuse PNG as an image bufferView and build the material, texture and image arrays.
			var materials = new List<object>
			{
				new Dictionary<string, object>
				{
					["name"] = "default",
					["pbrMetallicRoughness"] = new Dictionary<string, object>
					{
						["baseColorFactor"] = new[] { 0.78f, 0.74f, 0.7f, 1f },
						["metallicFactor"] = 0.0f,
						["roughnessFactor"] = 1.0f
					},
					["doubleSided"] = true
				}
			};
			var images = new List<object>();
			var glTextures = new List<object>();
			var textureIndexOf = new Dictionary<byte[], int>(ReferenceEqualityComparer.Instance);

			foreach (var (basePng, normalPng, alpha) in materialKeys)
			{
				var material = new Dictionary<string, object>
				{
					["name"] = $"mat{materials.Count}",
					["pbrMetallicRoughness"] = new Dictionary<string, object>
					{
						["baseColorTexture"] = new Dictionary<string, object>
						{
							["index"] = EmbedTexture(basePng),
							["texCoord"] = 0
						},
						["metallicFactor"] = 0.0f,
						["roughnessFactor"] = 1.0f
					},
					["doubleSided"] = true
				};
				if (normalPng is { Length: > 0 })
				{
					material["normalTexture"] = new Dictionary<string, object>
					{
						["index"] = EmbedTexture(normalPng),
						["texCoord"] = 0,
						// Half strength: the full BC5 relief over-darkens undersides and creases under the viewer's soft
						// lighting, while 0.5 keeps the ab, collarbone and muscle detail without the harsh shadows.
						["scale"] = 0.5f
					};
				}

				if (alpha == RenderMeshReader.AlphaMode.Cutout)
				{
					material["alphaMode"] = "MASK";
					material["alphaCutoff"] = 0.5f;
				}
				else if (alpha == RenderMeshReader.AlphaMode.Blend)
					material["alphaMode"] = "BLEND";

				materials.Add(material);
			}

			// Skin: a node per bone, each a child of node 0, the mesh node, so a bone's node index is 1 + its bone
			// index, plus the inverseBindMatrices accessor where entry j is inverse(bone[j].bindWorld). The matrices
			// are written in System.Numerics natural field order, which is exactly glTF's column-major encoding of the
			// equivalent column-vector matrix.
			var nodes = new List<object>
			{
				skinned
					? new Dictionary<string, object>
					{
						["mesh"] = 0,
						["skin"] = 0
					}
					: new Dictionary<string, object>
					{
						["mesh"] = 0
					}
			};
			object? skins = null;
			var sceneNodes = new List<int>
			{
				0
			};
			if (skinned)
			{
				var bones = skeleton!;
				var ibmAcc = AddAccessor(bin, bufferViews, accessors, -1, Float, bones.Count, "MAT4", w =>
				{
					foreach (var b in bones)
					{
						Matrix4x4.Invert(b.World, out var inv);
						foreach (var f in MatFields(inv))
							WriteF32(w, f);
					}
				});

				for (var j = 0; j < bones.Count; j++)
				{
					var b = bones[j];
					var node = new Dictionary<string, object>
					{
						["name"] = b.Name,
						["translation"] = new[] { b.LocalTranslation.X, b.LocalTranslation.Y, b.LocalTranslation.Z },
						["rotation"] = new[] { b.LocalRotation.X, b.LocalRotation.Y, b.LocalRotation.Z, b.LocalRotation.W }
					};
					if (b.Children is { Length: > 0 })
						node["children"] = b.Children.Where(c => c >= 0 && c < bones.Count).Select(c => 1 + c).ToArray();

					nodes.Add(node);
					if (b.Parent < 0)
						sceneNodes.Add(1 + j); // a root bone hangs off the scene alongside the mesh node
				}

				var rootBone = bones.Select((b, i) => (b, i)).FirstOrDefault(x => x.b.Parent < 0).i;
				skins = new[]
				{
					new Dictionary<string, object>
					{
						["joints"] = Enumerable.Range(0, bones.Count).Select(j => 1 + j).ToArray(),
						["inverseBindMatrices"] = ibmAcc,
						["skeleton"] = 1 + rootBone
					}
				};
			}

			var binBytes = bin.ToArray();
			var gltf = new Dictionary<string, object>
			{
				["asset"] = new Dictionary<string, object>
				{
					["version"] = "2.0",
					["generator"] = "Faolan RDB RenderMesh extractor"
				},
				["scene"] = 0,
				["scenes"] = new[]
				{
					new Dictionary<string, object>
					{
						["nodes"] = sceneNodes.ToArray()
					}
				},
				["nodes"] = nodes,
				["meshes"] = new[]
				{
					new Dictionary<string, object>
					{
						["primitives"] = primitives
					}
				},
				["materials"] = materials,
				["buffers"] = new[]
				{
					new Dictionary<string, object>
					{
						["byteLength"] = binBytes.Length
					}
				},
				["bufferViews"] = bufferViews,
				["accessors"] = accessors
			};
			if (skins != null)
				gltf["skins"] = skins;

			if (glTextures.Count > 0)
			{
				gltf["images"] = images;
				gltf["samplers"] = new[]
				{
					new Dictionary<string, object>
					{
						["wrapS"] = 10497,
						["wrapT"] = 10497,
						["magFilter"] = 9729,
						["minFilter"] = 9987
					}
				};
				gltf["textures"] = glTextures;
			}

			var json = JsonSerializer.SerializeToUtf8Bytes(gltf);
			return Assemble(json, binBytes);

			/// <summary>
		///     Embeds a PNG once as an image and texture, deduplicated by reference, and returns its glTF texture
		///     index.
		/// </summary>
			int EmbedTexture(byte[] png)
			{
				if (textureIndexOf.TryGetValue(png, out var existing))
					return existing;

				Align(bin);
				var imgOffset = (int)bin.Length;
				bin.Write(png);
				var imgBv = bufferViews.Count;
				bufferViews.Add(new Dictionary<string, object>
				{
					["buffer"] = 0,
					["byteOffset"] = imgOffset,
					["byteLength"] = png.Length
				});
				var imgIdx = images.Count;
				images.Add(new Dictionary<string, object>
				{
					["bufferView"] = imgBv,
					["mimeType"] = "image/png"
				});
				var texIdx = glTextures.Count;
				glTextures.Add(new Dictionary<string, object>
				{
					["source"] = imgIdx,
					["sampler"] = 0
				});
				textureIndexOf[png] = texIdx;
				return texIdx;
			}
		}

		private static int AddAccessor(MemoryStream bin, List<object> bufferViews, List<object> accessors, int target, int componentType, int count, string type, Action<MemoryStream> write,
			(float[] min, float[] max)? bounds = null)
		{
			Align(bin);
			var offset = (int)bin.Length;
			write(bin);
			var len = (int)bin.Length - offset;

			var bvIndex = bufferViews.Count;
			var bv = new Dictionary<string, object>
			{
				["buffer"] = 0,
				["byteOffset"] = offset,
				["byteLength"] = len
			};
			if (target >= 0) // Per the glTF spec, inverseBindMatrices (target -1) must not carry a bufferView target.
				bv["target"] = target;
			bufferViews.Add(bv);

			var acc = new Dictionary<string, object>
			{
				["bufferView"] = bvIndex,
				["componentType"] = componentType,
				["count"] = count,
				["type"] = type
			};
			if (bounds is { } b)
			{
				acc["min"] = b.min;
				acc["max"] = b.max;
			}

			accessors.Add(acc);
			return accessors.Count - 1;
		}

		private static void Align(MemoryStream s)
		{
			while (s.Length % 4 != 0)
				s.WriteByte(0);
		}

		private static byte[] Assemble(byte[] json, byte[] bin)
		{
			var jsonPad = Pad(json.Length, 0x20);
			var binPad = Pad(bin.Length, 0x00);
			var total = 12 + 8 + json.Length + jsonPad.Length + 8 + bin.Length + binPad.Length;

			using var ms = new MemoryStream(total);
			WriteU32(ms, GlbMagic);
			WriteU32(ms, 2);
			WriteU32(ms, (uint)total);

			WriteU32(ms, (uint)(json.Length + jsonPad.Length));
			WriteU32(ms, ChunkJson);
			ms.Write(json);
			ms.Write(jsonPad);

			WriteU32(ms, (uint)(bin.Length + binPad.Length));
			WriteU32(ms, ChunkBin);
			ms.Write(bin);
			ms.Write(binPad);
			return ms.ToArray();
		}

		private static (float[] min, float[] max) Bounds(float[] data, int comps)
		{
			var min = Enumerable.Repeat(float.MaxValue, comps).ToArray();
			var max = Enumerable.Repeat(float.MinValue, comps).ToArray();
			for (var i = 0; i < data.Length; i += comps)
			for (var c = 0; c < comps; c++)
			{
				min[c] = Math.Min(min[c], data[i + c]);
				max[c] = Math.Max(max[c], data[i + c]);
			}

			return (min, max);
		}

		/// <summary>
		///     Writes a <see cref="System.Numerics.Matrix4x4" /> in its natural row-major field order. For a row-vector
		///     matrix M that byte layout is identical to glTF's column-major encoding of M's column-vector equivalent
		///     (M transposed), so an inverse-bind matrix computed with System.Numerics serialises straight into a glTF
		///     inverseBindMatrices accessor.
		/// </summary>
		private static IEnumerable<float> MatFields(Matrix4x4 m)
		{
			return [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
		}

		private static byte[] Pad(int len, byte fill)
		{
			var rem = (4 - len % 4) % 4;
			return rem == 0
				? []
				: Enumerable.Repeat(fill, rem).ToArray();
		}

		private static long Q(float f)
		{
			return (long)MathF.Round(f * 1000f);
			// Weld tolerance: 1 unit is 1 mm at AoC scale.
		}

		/// <summary>
		///     The vertex normal of every sub-mesh. A skinned character part (body, head, worn armour) keeps the normal
		///     its exporter stored when that agrees with the welded smooth normal (<see cref="UseAuthoredNormals" />):
		///     the client lights with it, and it carries what the triangles alone cannot, such as a smooth fall-off
		///     from the jaw onto the neck where the head mesh ends on the body. Every other part is smoothed on its
		///     own, welded by position. Along a seam two parts share, a vertex on the open edge of two or more
		///     sub-meshes at one position (the head's neck edge stitched onto the body's neck opening) takes the sum
		///     over all of them, so both sides shade alike and the join does not show as a crease.
		/// </summary>
		private static float[][] SmoothNormals(IReadOnlyList<RenderMeshReader.SubMesh> subs)
		{
			var own = new float[subs.Count][];
			var seam = new Dictionary<(long, long, long), (float X, float Y, float Z, int Parts)>();
			for (var si = 0; si < subs.Count; si++)
			{
				var (pos, idx) = (subs[si].Positions, subs[si].Indices);
				var (acc, rep) = FaceSums(pos, idx);
				// The part's own normal per vertex, unit length so a seam sum weighs a welded part and an authored part
				// alike. An authored normal is kept per vertex rather than per welded representative: it is already the
				// same on the split copies of one point, and where it is not (the inside of the mouth) the split is
				// deliberate.
				var authored = UseAuthoredNormals(subs[si]);
				var n = new float[pos.Length];
				for (var i = 0; i < pos.Length / 3; i++)
				{
					var src = authored
						? subs[si].Normals!
						: acc;
					var at = authored
						? i
						: rep[i];
					float x = src[at * 3], y = src[at * 3 + 1], z = src[at * 3 + 2];
					var len = MathF.Sqrt(x * x + y * y + z * z);
					if (len > 1e-8f)
						(n[i * 3], n[i * 3 + 1], n[i * 3 + 2]) = (x / len, y / len, z / len);
				}

				own[si] = n;

				// Open edges come from the welded mesh, so a UV-island split is not mistaken for a boundary.
				foreach (var r in OpenEdgeVertices(rep, idx))
				{
					var key = (Q(pos[r * 3]), Q(pos[r * 3 + 1]), Q(pos[r * 3 + 2]));
					seam.TryGetValue(key, out var sum);
					seam[key] = (sum.X + n[r * 3], sum.Y + n[r * 3 + 1], sum.Z + n[r * 3 + 2], sum.Parts + 1);
				}
			}

			var result = new float[subs.Count][];
			for (var si = 0; si < subs.Count; si++)
			{
				var pos = subs[si].Positions;
				var n = own[si];
				var vc = pos.Length / 3;
				var normals = new float[vc * 3];
				for (var i = 0; i < vc; i++)
				{
					float x = n[i * 3], y = n[i * 3 + 1], z = n[i * 3 + 2];
					if (seam.TryGetValue((Q(pos[i * 3]), Q(pos[i * 3 + 1]), Q(pos[i * 3 + 2])), out var shared) && shared.Parts > 1)
						(x, y, z) = (shared.X, shared.Y, shared.Z);

					var len = MathF.Sqrt(x * x + y * y + z * z);
					if (len <= 1e-8f)
					{
						normals[i * 3 + 1] = 1f; // degenerate fallback (up)
						continue;
					}

					normals[i * 3] = x / len;
					normals[i * 3 + 1] = y / len;
					normals[i * 3 + 2] = z / len;
				}

				result[si] = normals;
			}

			return result;
		}

		/// <summary>
		///     Whether a sub-mesh's stored normals are its exporter's: a skinned part whose UBYTE4N NORMAL agrees with
		///     the faces around each vertex on most vertices (median dot at least 0.9). Props and parts whose stored
		///     normal is something else keep the welded normal.
		/// </summary>
		private static bool UseAuthoredNormals(RenderMeshReader.SubMesh sub)
		{
			if (!sub.IsSkinned || sub.Normals is not { } n || n.Length != sub.Positions.Length || n.Length == 0)
				return false;

			// Each stored normal is compared with the faces that use that very vertex, not with the sum welded by
			// position. Double-sided cloth puts an outer and an inner layer over the same positions (the Faded Blue Vest,
			// 295667): welding sums their opposite faces to about nothing, which rejected its correct stored normals and
			// left the cancelled sums to fall back to straight up, lighting the vest grey with a black patch.
			var own = new float[n.Length];
			var (pos, idx) = (sub.Positions, sub.Indices);
			for (var t = 0; t + 2 < idx.Length; t += 3)
			{
				int a = idx[t], b = idx[t + 1], c = idx[t + 2];
				float ex1 = pos[b * 3] - pos[a * 3], ey1 = pos[b * 3 + 1] - pos[a * 3 + 1], ez1 = pos[b * 3 + 2] - pos[a * 3 + 2];
				float ex2 = pos[c * 3] - pos[a * 3], ey2 = pos[c * 3 + 1] - pos[a * 3 + 1], ez2 = pos[c * 3 + 2] - pos[a * 3 + 2];
				float nx = ey1 * ez2 - ez1 * ey2, ny = ez1 * ex2 - ex1 * ez2, nz = ex1 * ey2 - ey1 * ex2;
				foreach (var v in (ReadOnlySpan<int>)[a, b, c])
				{
					own[v * 3] += nx;
					own[v * 3 + 1] += ny;
					own[v * 3 + 2] += nz;
				}
			}

			var dots = new List<float>(n.Length / 3);
			for (var i = 0; i < n.Length / 3; i++)
			{
				float ax = own[i * 3], ay = own[i * 3 + 1], az = own[i * 3 + 2];
				float la = MathF.Sqrt(ax * ax + ay * ay + az * az), ln = MathF.Sqrt(n[i * 3] * n[i * 3] + n[i * 3 + 1] * n[i * 3 + 1] + n[i * 3 + 2] * n[i * 3 + 2]);
				if (la > 1e-8f && ln > 1e-8f)
					dots.Add((ax * n[i * 3] + ay * n[i * 3 + 1] + az * n[i * 3 + 2]) / (la * ln));
			}

			if (dots.Count == 0)
				return false;

			dots.Sort();
			return dots[dots.Count / 2] >= 0.9f;
		}

		/// <summary>The welded vertices (representatives) on an edge used by exactly one triangle.</summary>
		private static HashSet<int> OpenEdgeVertices(int[] rep, int[] idx)
		{
			var uses = new Dictionary<(int, int), int>();
			for (var t = 0; t + 2 < idx.Length; t += 3)
			{
				for (var k = 0; k < 3; k++)
				{
					int a = rep[idx[t + k]], b = rep[idx[t + (k + 1) % 3]];
					var e = a < b
						? (a, b)
						: (b, a);
					uses[e] = uses.GetValueOrDefault(e) + 1;
				}
			}

			var open = new HashSet<int>();
			foreach (var ((a, b), n) in uses)
			{
				if (n == 1)
				{
					open.Add(a);
					open.Add(b);
				}
			}

			return open;
		}

		/// <summary>
		///     Per-vertex area-weighted face-normal sums (unnormalized), kept on each welded representative, with
		///     vertices welded by quantized position so that the smoothing crosses UV-island seams, where the mesh
		///     duplicates a vertex with the same XYZ but a different UV. Without the weld, seam-split vertices each keep
		///     only their own faces' normals and the surface shades faceted.
		/// </summary>
		private static (float[] Acc, int[] Rep) FaceSums(float[] pos, int[] idx)
		{
			var vc = pos.Length / 3;
			var rep = new int[vc];
			var byPos = new Dictionary<(long, long, long), int>(vc);
			for (var i = 0; i < vc; i++)
			{
				var key = (Q(pos[i * 3]), Q(pos[i * 3 + 1]), Q(pos[i * 3 + 2]));
				if (!byPos.TryGetValue(key, out var r))
					byPos[key] = r = i;
				rep[i] = r;
			}

			var acc = new float[vc * 3];
			for (var t = 0; t + 2 < idx.Length; t += 3)
			{
				int a = idx[t], b = idx[t + 1], c = idx[t + 2];
				// The face normal (B-A) x (C-A) has twice the triangle's area as its magnitude, so the sum is
				// area-weighted.
				float ex1 = pos[b * 3] - pos[a * 3], ey1 = pos[b * 3 + 1] - pos[a * 3 + 1], ez1 = pos[b * 3 + 2] - pos[a * 3 + 2];
				float ex2 = pos[c * 3] - pos[a * 3], ey2 = pos[c * 3 + 1] - pos[a * 3 + 1], ez2 = pos[c * 3 + 2] - pos[a * 3 + 2];
				float nx = ey1 * ez2 - ez1 * ey2, ny = ez1 * ex2 - ex1 * ez2, nz = ex1 * ey2 - ey1 * ex2;
				foreach (var v in (ReadOnlySpan<int>)[a, b, c])
				{
					var r = rep[v];
					acc[r * 3] += nx;
					acc[r * 3 + 1] += ny;
					acc[r * 3 + 2] += nz;
				}
			}

			return (acc, rep);
		}

		private static void WriteF32(Stream s, float v)
		{
			Span<byte> b = stackalloc byte[4];
			BinaryPrimitives.WriteSingleLittleEndian(b, v);
			s.Write(b);
		}

		private static void WriteU32(Stream s, uint v)
		{
			Span<byte> b = stackalloc byte[4];
			BinaryPrimitives.WriteUInt32LittleEndian(b, v);
			s.Write(b);
		}
	}
}
