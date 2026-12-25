// © Anamnesis.
// Licensed under the MIT license.

namespace Anamnesis.Core;

using Anamnesis.Memory;
using Anamnesis.Services;
using Microsoft.Extensions.ObjectPool;
using PropertyChanged;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using XivToolsWpf.Math3D.Extensions;

/// <summary>
/// Represents a bone in a skeleton, providing mechanisms for reading and writing transforms,
/// synchronizing with memory, and handling linked bones.
/// </summary>
[AddINotifyPropertyChangedInterface]
public class Bone : ITransform
{
	public const float EQUALITY_TOLERANCE = 0.00001f;
	private static readonly ObjectPool<Stack<(Bone Bone, bool WriteLinked, Transform? PrecalcParent)>> s_boneWriteStackPool
		= ObjectPool.Create<Stack<(Bone Bone, bool WriteLinked, Transform? PrecalcParent)>>();
	private static readonly ObjectPool<Stack<Bone>> s_boneReadStackPool = ObjectPool.Create<Stack<Bone>>();
	private static readonly HashSet<string> s_attachmentBoneNames = new() { "n_buki_r", "n_buki_l", "j_buki_sebo_r", "j_buki_sebo_l" };
	private static bool s_scaleLinked = true;
	private readonly Lock transformLock = new();
	private TransformAxes zeroParentScaleAxes = TransformAxes.None;
	private bool hasInitialReading = false;
	private bool isDirty = false;
	private Vector3 position;
	private Quaternion rotation;
	private Vector3 scale;

	/// <summary>
	/// Initializes a new instance of the <see cref="Bone"/> class.
	/// </summary>
	/// <param name="skeleton">The skeleton to which this bone belongs.</param>
	/// <param name="transformMemories">The list of transform memory objects linked to this bone.</param>
	/// <param name="name">The bone's internal name.</param>
	/// <param name="partialSkeletonIndex">The index of the bone in the partial skeleton.</param>
	/// <param name="parent">The parent bone, if any.</param>
	public Bone(Skeleton skeleton, List<TransformMemory> transformMemories, string name, int partialSkeletonIndex, Bone? parent = null)
	{
		this.Skeleton = skeleton;
		this.Name = name;
		this.PartialSkeletonIndex = partialSkeletonIndex;
		this.Parent = parent;
		this.TransformMemories = transformMemories;

		this.Position = this.TransformMemory?.Position ?? Vector3.Zero;
		this.Rotation = this.TransformMemory?.Rotation ?? Quaternion.Identity;
		this.Scale = this.TransformMemory?.Scale ?? Vector3.Zero;
	}

	[Flags]
	private enum TransformAxes : byte
	{
		None = 0,
		X = 1 << 0,
		Y = 1 << 1,
		Z = 1 << 2,
	}

	/// <summary>Gets or sets the skeleton to which this bone belongs.</summary>
	public Skeleton Skeleton { get; protected set; }

	/// <summary>Gets all transform memory objects linked to this bone.</summary>
	public List<TransformMemory> TransformMemories { get; }

	/// <summary>Gets the primary transform memory object for this bone.</summary>
	public TransformMemory? TransformMemory => this.TransformMemories.FirstOrDefault();

	/// <summary> Gets or sets the parent bone of this bone.</summary>
	public Bone? Parent { get; protected set; }

	/// <summary>Gets or sets the index of the bone in the partial skeleton.</summary>
	public int PartialSkeletonIndex { get; protected set; }

	/// <summary>Gets or sets the list of child bones of this bone.</summary>
	public List<Bone> Children { get; protected set; } = new();

	/// <summary>Gets or sets the bone's internal name.</summary>
	public string Name { get; protected set; }

	/// <summary>Gets or sets the list of bones linked to this bone.</summary>
	public List<Bone> LinkedBones { get; set; } = new();

	/// <summary> Gets or sets a value indicating whether the transform of this bone is locked.</summary>
	public bool IsTransformLocked { get; set; } = false;

	/// <inheritdoc/>
	public bool CanTranslate => PoseService.Instance.IsEnabled && !this.IsTransformLocked;

	/// <summary>
	/// Gets or sets the parent-relative position of the bone.
	/// If the bone has no parent, this value will be relative to the root of the skeleton.
	/// </summary>
	/// <remarks>
	/// If you want to get character-relative position, use the position in <see cref="TransformMemory"/> property instead.
	/// </remarks>
	public Vector3 Position
	{
		get => this.position;
		set
		{
			if (this.position != value && !this.position.IsApproximately(value, EQUALITY_TOLERANCE))
			{
				this.position = value;
				this.isDirty = true;
			}
		}
	}

	/// <inheritdoc/>
	public bool CanRotate => PoseService.Instance.IsEnabled && !this.IsTransformLocked;

	/// <summary>
	/// Gets or sets the parent-relative rotation of the bone.
	/// If the bone has no parent, this value will be relative to the root of the skeleton.
	/// </summary>
	/// <remarks>
	/// If you want to get character-relative rotation, use the rotation in <see cref="TransformMemory"/> property instead.
	/// </remarks>
	public Quaternion Rotation
	{
		get => this.rotation;
		set
		{
			if (this.rotation != value && !this.rotation.IsApproximately(value, EQUALITY_TOLERANCE))
			{
				this.rotation = value;
				this.isDirty = true;
			}
		}
	}

	/// <summary>Gets the root rotation of the bone.</summary>
	public Quaternion RootRotation => this.Parent == null
		? this.Skeleton.RootRotation
		: Quaternion.Normalize(this.Skeleton.RootRotation * this.Parent.TransformMemory!.Rotation);

	/// <inheritdoc/>
	public bool CanScale => PoseService.Instance.IsEnabled && !this.IsTransformLocked;

	/// <summary>Gets or sets the scale of the bone.</summary>
	public Vector3 Scale
	{
		get => this.scale;
		set
		{
			if (this.scale != value && !this.scale.IsApproximately(value, EQUALITY_TOLERANCE))
			{
				this.scale = value;
				this.isDirty = true;
			}
		}
	}

	/// <summary>Gets a value indicating whether this bone is an attachment bone.</summary>
	/// <remarks>
	/// Attachment bones are bones that are used to attach items to a character, such as weapons or shields.
	/// </remarks>
	public bool IsAttachmentBone => s_attachmentBoneNames.Contains(this.Name);

	/// <inheritdoc/>
	public bool CanLinkScale => !this.IsAttachmentBone;

	/// <inheritdoc/>
	public bool ScaleLinked
	{
		get => this.IsAttachmentBone || s_scaleLinked;
		set => s_scaleLinked = value;
	}

	/// <summary>Gets or sets a value indicating whether linked bones are enabled.</summary>
	public bool EnableLinkedBones
	{
		get => this.LinkedBones.Count > 0 && SettingsService.Current.PosingBoneLinks.Get(this.Name, true);
		set
		{
			SettingsService.Current.PosingBoneLinks.Set(this.Name, value);
			foreach (var link in this.LinkedBones)
			{
				SettingsService.Current.PosingBoneLinks.Set(link.Name, value);
			}
		}
	}

	/// <summary>
	/// Gets a value indicating whether the object's transform has been
	/// modified by Anamnesis but not synchronized with the game's memory.
	/// </summary>
	public bool IsDirty
	{
		get => this.isDirty;
		private set => this.isDirty = value;
	}

	/// <summary>Sorts the specified bones by their depth in the skeleton hierarchy.</summary>
	/// <param name="bones">The enumerable collection of bones to sort.</param>
	/// <returns>The sorted list of bones.</returns>
	public static List<Bone> SortBonesByHierarchy(IEnumerable<Bone> bones)
		=> bones.OrderBy(bone => Bone.GetBoneDepth(bone)).ToList();

	/// <summary>
	/// Converts a local (parent-relative) transform to model (character-relative) space.
	/// </summary>
	/// <param name="localTransform">The local transform.</param>
	/// <param name="parentTransform">The parent's character-relative transform.</param>
	/// <returns>The model space transform.</returns>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static Transform LocalToModelSpace(Transform localTransform, Transform parentTransform)
	{
		// Apply the parent's scale, then character-relative rotation to the local position
		Vector3 scaledLocalPos = localTransform.Position * parentTransform.Scale;
		Vector3 modelPosition = Vector3.Transform(scaledLocalPos, parentTransform.Rotation) + parentTransform.Position;

		// Apply the parent's character-relative rotation to the local rotation
		Quaternion modelRotation = Quaternion.Normalize(parentTransform.Rotation * localTransform.Rotation);

		return new Transform
		{
			Position = modelPosition,
			Rotation = modelRotation,
			Scale = localTransform.Scale, // Scale is not affected by parent transform
		};
	}

	/// <summary>
	/// Converts a model (character-relative) transform to local (parent-relative) space.
	/// </summary>
	/// <param name="modelTransform">The model transform.</param>
	/// <param name="parentTransform">The parent's character-relative transform.</param>
	/// <returns>The local space transform.</returns>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static Transform ModelToLocalSpace(Transform modelTransform, Transform parentTransform)
	{
		// Subtract the parent's character-relative position from the model position
		Vector3 localPosition = modelTransform.Position - parentTransform.Position;

		// Apply the inverse of the parent's character-relative rotation and scale to the local position
		Quaternion parentRotInverse = Quaternion.Conjugate(parentTransform.Rotation);
		localPosition = Vector3.Transform(localPosition, parentRotInverse);

		if (parentTransform.Scale.X != 1.0f && parentTransform.Scale.X != 0)
		{
			localPosition.X /= parentTransform.Scale.X;
		}

		if (parentTransform.Scale.Y != 1.0f && parentTransform.Scale.Y != 0)
		{
			localPosition.Y /= parentTransform.Scale.Y;
		}

		if (parentTransform.Scale.Z != 1.0f && parentTransform.Scale.Z != 0)
		{
			localPosition.Z /= parentTransform.Scale.Z;
		}

		// Apply the inverse of the parent's character-relative rotation to the model rotation
		Quaternion localRotation = Quaternion.Normalize(parentRotInverse * modelTransform.Rotation);

		return new Transform
		{
			Position = localPosition,
			Rotation = localRotation,
			Scale = modelTransform.Scale, // Scale is not affected by parent transform
		};
	}

	/// <summary>
	/// Gets the depth of the specified bone in the skeleton hierarchy.
	/// </summary>
	/// <param name="bone">The bone whose depth is to be determined.</param>
	/// <returns>The depth of the bone in the hierarchy.</returns>
	public static int GetBoneDepth(Bone bone)
	{
		int depth = 0;
		while (bone.Parent != null)
		{
			depth++;
			bone = bone.Parent;
		}

		return depth;
	}

	/// <summary>Reads the transform of the bone from game memory or a snapshot.</summary>
	/// <remarks>
	/// Snapshots are primarily used by the skeleton object to optimize memory reads.
	/// </remarks>
	/// <param name="readChildren">Whether to read the transforms of child bones.</param>
	public virtual void ReadTransform(bool readChildren = false)
	{
		if (this.TransformMemories.Count == 0)
			return;

		var bonesToProcess = s_boneReadStackPool.Get();
		try
		{
			bonesToProcess.Push(this);

			while (bonesToProcess.Count > 0)
			{
				Bone currentBone = bonesToProcess.Pop();

				if (currentBone.TransformMemories.Count == 0)
					continue;

				var transformStruct = currentBone.TransformMemories[0].Transform;
				Transform localTransform;
				TransformAxes zeroParentScaleAxes = TransformAxes.None;

				unsafe
				{
					Transform modelTransform = *(Transform*)&transformStruct;

					// Convert the character-relative transform into a parent-relative transform
					if (currentBone.Parent != null)
					{
						Transform parentTransform = default;
						if (currentBone.Parent.TransformMemories.Count > 0)
						{
							var parentTransformStruct = currentBone.Parent.TransformMemories[0].Transform;
							parentTransform = *(Transform*)&parentTransformStruct;
						}

						// Record and reset zero-scale parent axes to 1 so ModelToLocalSpace leaves them unscaled
						zeroParentScaleAxes = GetZeroScaleAxes(parentTransform.Scale);
						if (zeroParentScaleAxes != TransformAxes.None)
						{
							parentTransform.Scale = ResetScaleAxes(parentTransform.Scale, zeroParentScaleAxes);
						}

						localTransform = ModelToLocalSpace(modelTransform, parentTransform);
					}
					else
					{
						localTransform = modelTransform;
					}
				}

				lock (currentBone.transformLock)
				{
					bool changed = false;
					if (currentBone.position != localTransform.Position && !currentBone.position.IsApproximately(localTransform.Position, EQUALITY_TOLERANCE))
					{
						currentBone.Position = localTransform.Position;
						changed = true;
					}

					if (currentBone.rotation != localTransform.Rotation && !currentBone.rotation.IsApproximately(localTransform.Rotation, EQUALITY_TOLERANCE))
					{
						currentBone.Rotation = localTransform.Rotation;
						changed = true;
					}

					if (currentBone.scale != localTransform.Scale && !currentBone.scale.IsApproximately(localTransform.Scale, EQUALITY_TOLERANCE))
					{
						currentBone.Scale = localTransform.Scale;
						changed = true;
					}

					currentBone.zeroParentScaleAxes = zeroParentScaleAxes;
					currentBone.hasInitialReading = true;
					if (changed || currentBone.isDirty)
					{
						currentBone.isDirty = false;
					}
				}

				if (readChildren)
				{
					var children = currentBone.Children;
					for (int i = 0; i < children.Count; i++)
					{
						bonesToProcess.Push(children[i]);
					}
				}
			}
		}
		finally
		{
			bonesToProcess.Clear();
			s_boneReadStackPool.Return(bonesToProcess);
		}
	}

	/// <summary>Writes the transform of the bone to game memory.</summary>
	/// <param name="writeChildren">Whether to write the transforms of child bones.</param>
	/// <param name="writeLinked">Whether to write the transforms of linked bones.</param>
	public virtual void WriteTransform(bool writeChildren = true, bool writeLinked = true)
	{
		var bonesToProcess = s_boneWriteStackPool.Get();
		try
		{
			bool initialTriggerLinks = writeLinked && this.isDirty;
			bonesToProcess.Push((this, initialTriggerLinks, null));

			while (bonesToProcess.Count > 0)
			{
				var (currentBone, currentTriggerLinks, precalcParent) = bonesToProcess.Pop();

				var transformMemories = currentBone.TransformMemories;
				if (transformMemories.Count == 0)
					continue;

				// Carry out initial transform if it hasn't been done yet
				if (!currentBone.hasInitialReading)
				{
					currentBone.ReadTransform();
				}

				Transform parentTransform = default;
				if (currentBone.Parent != null)
				{
					if (precalcParent.HasValue)
					{
						parentTransform = precalcParent.Value;
					}
					else if (currentBone.Parent.TransformMemories.Count > 0)
					{
						var pts = currentBone.Parent.TransformMemories[0].Transform;
						unsafe
						{
							parentTransform = *(Transform*)&pts;
						}
					}

					// Reset parent scale axes that were zero on read so LocalToModelSpace does not collapse child positions
					if (currentBone.zeroParentScaleAxes != TransformAxes.None)
					{
						parentTransform.Scale = ResetScaleAxes(parentTransform.Scale, currentBone.zeroParentScaleAxes);
					}
				}

				// Calculate deltas for linked Bones
				Quaternion rotDelta = Quaternion.Identity;
				Vector3 scaleDelta = Vector3.One;
				Vector3 posDelta = Vector3.Zero;

				bool doLinkUpdate = currentTriggerLinks && currentBone.EnableLinkedBones;
				if (doLinkUpdate)
				{
					var memory = currentBone.TransformMemory!;
					Transform memModel = new()
					{
						Position = memory.Position,
						Rotation = memory.Rotation,
						Scale = memory.Scale,
					};

					Transform memLocal = currentBone.Parent != null ? ModelToLocalSpace(memModel, parentTransform) : memModel;
					rotDelta = currentBone.Rotation * Quaternion.Inverse(memLocal.Rotation);
					scaleDelta = new Vector3(
						memLocal.Scale.X != 0 ? currentBone.Scale.X / memLocal.Scale.X : 1,
						memLocal.Scale.Y != 0 ? currentBone.Scale.Y / memLocal.Scale.Y : 1,
						memLocal.Scale.Z != 0 ? currentBone.Scale.Z / memLocal.Scale.Z : 1);
					posDelta = currentBone.Position - memLocal.Position;
				}

				Transform modelTransform = new()
				{
					Position = currentBone.Position,
					Rotation = currentBone.Rotation,
					Scale = currentBone.Scale,
				};

				if (currentBone.Parent != null)
				{
					modelTransform = LocalToModelSpace(modelTransform, parentTransform);
				}

				lock (currentBone.transformLock)
				{
					for (int i = 0; i < transformMemories.Count; ++i)
					{
						transformMemories[i].EnableReading = false;
					}

					bool changed = false;

					for (int i = 0; i < transformMemories.Count; ++i)
					{
						if (currentBone.IsTransformLocked)
							continue;

						var tm = transformMemories[i];
						if (tm.Position != modelTransform.Position && !tm.Position.IsApproximately(modelTransform.Position, EQUALITY_TOLERANCE))
						{
							tm.Position = modelTransform.Position;
							changed = true;
						}

						if (tm.Scale != modelTransform.Scale && !tm.Scale.IsApproximately(modelTransform.Scale, EQUALITY_TOLERANCE))
						{
							tm.Scale = modelTransform.Scale;
							changed = true;
						}

						if (tm.Rotation != modelTransform.Rotation && !tm.Rotation.IsApproximately(modelTransform.Rotation, EQUALITY_TOLERANCE))
						{
							tm.Rotation = modelTransform.Rotation;
							changed = true;
						}
					}

					if (changed || currentBone.isDirty)
					{
						currentBone.isDirty = false;
						if (doLinkUpdate)
						{
							foreach (var link in currentBone.LinkedBones)
							{
								link.Rotation = Quaternion.Normalize(rotDelta * link.Rotation);
								link.Scale *= scaleDelta;
								link.Position += posDelta;
								bonesToProcess.Push((link, false, null));
							}
						}

						if (writeChildren)
						{
							ParentingMode mode = PoseService.Instance.ParentingMode;
							foreach (var child in currentBone.Children)
							{
								if (mode == ParentingMode.Full)
								{
									bonesToProcess.Push((child, false, modelTransform));
								}
								else if (mode == ParentingMode.PositionOnly)
								{
									var childMemory = child.TransformMemory;
									if (childMemory != null)
									{
										Quaternion parentRotInverse = Quaternion.Conjugate(modelTransform.Rotation);
										child.Rotation = Quaternion.Normalize(parentRotInverse * childMemory.Rotation);
									}

									bonesToProcess.Push((child, false, modelTransform));
								}
								else
								{
									child.ReadTransform(true);
								}
							}
						}
					}

					for (int i = 0; i < transformMemories.Count; ++i)
					{
						transformMemories[i].EnableReading = true;
					}
				}
			}
		}
		finally
		{
			bonesToProcess.Clear();
			s_boneWriteStackPool.Return(bonesToProcess);
		}
	}

	/// <summary>Gets the descendants of this bone.</summary>
	/// <returns>The list of descendant bones.</returns>
	public List<Bone> GetDescendants()
	{
		List<Bone> descendants = new();
		Stack<Bone> stack = new(this.Children);

		while (stack.Count > 0)
		{
			Bone current = stack.Pop();
			descendants.Add(current);
			foreach (Bone child in current.Children)
			{
				stack.Push(child);
			}
		}

		return descendants;
	}

	/// <summary>Determines whether the bone has the specified target bone as an ancestor.</summary>
	/// <param name="target">The target bone to check.</param>
	/// <returns>True if the target bone is an ancestor of this bone; otherwise, false.</returns>
	public bool HasAncestor(Bone target)
	{
		Bone? current = this.Parent;
		while (current != null)
		{
			if (current == target)
				return true;
			current = current.Parent;
		}

		return false;
	}

	/// <summary>Returns a string that represents the current object.</summary>
	/// <returns>A string that represents the current object.</returns>
	public override string ToString() => base.ToString() + "(" + this.Name + ")";

	/// <summary>Sets the parent of this bone.</summary>
	/// <param name="newParent">The new parent bone.</param>
	internal virtual void SetParent<TBone>(TBone newParent)
		where TBone : Bone?
	{
		this.Parent?.Children.Remove(this);
		this.Parent = newParent;
		newParent?.Children.Add(this);
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static TransformAxes GetZeroScaleAxes(Vector3 scale)
	{
		if (scale == Vector3.One)
			return TransformAxes.None;

		TransformAxes axes = TransformAxes.None;
		if (MathF.Abs(scale.X) <= EQUALITY_TOLERANCE)
			axes |= TransformAxes.X;
		if (MathF.Abs(scale.Y) <= EQUALITY_TOLERANCE)
			axes |= TransformAxes.Y;
		if (MathF.Abs(scale.Z) <= EQUALITY_TOLERANCE)
			axes |= TransformAxes.Z;

		return axes;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static Vector3 ResetScaleAxes(Vector3 scale, TransformAxes axes) => new(
		(axes & TransformAxes.X) != 0 ? 1.0f : scale.X,
		(axes & TransformAxes.Y) != 0 ? 1.0f : scale.Y,
		(axes & TransformAxes.Z) != 0 ? 1.0f : scale.Z);
}
