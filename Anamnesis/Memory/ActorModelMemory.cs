// © Anamnesis.
// Licensed under the MIT license.

namespace Anamnesis.Memory;

using Anamnesis.GameData;
using System;
using System.ComponentModel;

public class ActorModelMemory : DrawObjectMemory
{
	[Flags]
	public enum AnimationLoadFlags : uint
	{
		None = 0,
		Base = 1 << 0,
		Mount = 1 << 3,
		Ornament = 1 << 4,
	}

	/// <summary>
	/// Gets or sets the main-hand weapon memory object.
	/// </summary>
	[Bind(0x030, BindFlags.Pointer)]
	public new ExtendedWeaponMemory? ChildObject
	{
		get => base.ChildObject as ExtendedWeaponMemory;
		set
		{
			if (base.ChildObject == value)
				return;

			base.ChildObject = value;
			this.OnPropertyChanged(nameof(base.ChildObject));
			this.OnPropertyChanged(nameof(this.ChildObject));
		}
	}

	[Bind(0x0A0, BindFlags.Pointer | BindFlags.OnlyInGPose | BindFlags.DontCacheOffsets, SyncGroup = "Skeleton")] public SkeletonMemory? Skeleton { get; set; }
	[Bind(0x0D8, BindFlags.DontCacheOffsets)] public AttachMemory? Attach { get; set; }
	[Bind(0x150, BindFlags.Pointer)] public BustMemory? Bust { get; set; }
	[Bind(0x290)] public Color Tint { get; set; }
	[Bind(0x2A4)] public float Height { get; set; }
	[Bind(0x2E0)] public float Wetness { get; set; }
	[Bind(0x2EC)] public float Drenched { get; set; }
	[Bind(0x2F4)] public AnimationLoadFlags AnimationLoadDone { get; set; }
	[Bind(0xAA0)] public short DataPath { get; set; }
	[Bind(0xAA4)] public byte DataHead { get; set; }
	[Bind(0xBF0, BindFlags.Pointer)] public ConstantBufferMemory<ExtendedAppearanceMemory>? CustomizeParameterCBuffer { get; private set; }

	public bool LockWetness
	{
		get => this.IsFrozen(nameof(ActorModelMemory.Wetness));
		set => this.SetFrozen(nameof(ActorModelMemory.Wetness), value);
	}

	public bool ForceDrenched
	{
		get => this.IsFrozen(nameof(ActorModelMemory.Drenched));
		set => this.SetFrozen(nameof(ActorModelMemory.Drenched), value, value ? 5f : 0f);
	}

	public bool IsHuman
	{
		get
		{
			if (!Enum.IsDefined(typeof(DataPaths), this.DataPath))
				return false;

			if (this.Parent is ActorMemory actor)
				return actor.ModelType == 0;

			return false;
		}
	}

	public ExtendedAppearanceMemory? ExtendedAppearance
		=> this.IsHuman ? this.CustomizeParameterCBuffer?.TryGetSourcePtr() : null;

	protected override bool CanRead(BindInfo bind)
	{
		if (bind.Name == nameof(this.CustomizeParameterCBuffer))
		{
			// No extended appearance for anything that isn't a player!
			if (!this.IsHuman)
			{
				if (this.CustomizeParameterCBuffer != null)
				{
					this.CustomizeParameterCBuffer?.Dispose();
					this.CustomizeParameterCBuffer = null;
				}

				return false;
			}
		}

		return base.CanRead(bind);
	}

	protected override void OnSelfPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == nameof(this.Height) && this.Height <= 0)
		{
			this.Height = 0.1f;
		}

		base.OnSelfPropertyChanged(sender, e);
	}
}
