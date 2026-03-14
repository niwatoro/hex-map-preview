using Godot;
using System;

[Tool]
public partial class HexMapPreview : Node3D
{
	[ExportGroup("Tiles")]
	[Export] public PackedScene LandTileScene { get; set; }
	[Export] public PackedScene SeaTileScene { get; set; }

	[ExportGroup("Map Size")]
	[Export] public int LandRadius { get; set; } = 3;
	[Export] public int SeaThickness { get; set; } = 1;

	[ExportGroup("Layout")]
	[Export] public float HexRadius { get; set; } = 1.0f;
	[Export] public float LandElevationY { get; set; } = 0.0f;
	[Export] public float SeaElevationY { get; set; } = 0.0f;

	[ExportGroup("Editor Preview")]
	[Export] public bool SavePreviewIntoScene { get; set; } = false;

	[ExportToolButton("Generate Preview")]
	public Callable GeneratePreviewButton => Callable.From(GeneratePreview);

	[ExportToolButton("Clear Preview")]
	public Callable ClearPreviewButton => Callable.From(ClearPreview);

	private const float SQRT3 = 1.7320508f;
	private const string PreviewRootName = "PreviewRoot";

	public override void _Ready()
	{
		if (!Engine.IsEditorHint())
			return;

		EnsurePreviewRoot();
	}

	private Node3D EnsurePreviewRoot()
	{
		var previewRoot = GetNodeOrNull<Node3D>(PreviewRootName);
		if (previewRoot != null)
			return previewRoot;

		previewRoot = new Node3D
		{
			Name = PreviewRootName
		};
		AddChild(previewRoot);

		if (SavePreviewIntoScene && GetTree().EditedSceneRoot != null)
			previewRoot.Owner = GetTree().EditedSceneRoot;

		return previewRoot;
	}

	private void GeneratePreview()
	{
		if (!Engine.IsEditorHint())
			return;

		if (LandTileScene == null)
		{
			GD.PushWarning("LandTileScene が未設定です。");
			return;
		}

		if (SeaThickness > 0 && SeaTileScene == null)
		{
			GD.PushWarning("SeaThickness が 1 以上ですが SeaTileScene が未設定です。");
			return;
		}

		ClearPreview();

		var previewRoot = EnsurePreviewRoot();
		var editedSceneRoot = GetTree().EditedSceneRoot;
		int totalRadius = LandRadius + SeaThickness;

		for (int q = -totalRadius; q <= totalRadius; q++)
		{
			int rMin = Math.Max(-totalRadius, -q - totalRadius);
			int rMax = Math.Min(totalRadius, -q + totalRadius);

			for (int r = rMin; r <= rMax; r++)
			{
				int distance = HexDistanceFromOrigin(q, r);

				PackedScene sceneToSpawn = null;
				float y = 0.0f;
				string prefix = "";

				if (distance <= LandRadius)
				{
					sceneToSpawn = LandTileScene;
					y = LandElevationY;
					prefix = "Land";
				}
				else if (distance <= totalRadius)
				{
					sceneToSpawn = SeaTileScene;
					y = SeaElevationY;
					prefix = "Sea";
				}

				if (sceneToSpawn == null)
					continue;

				var tile = sceneToSpawn.Instantiate<Node3D>();
				tile.Name = $"{prefix}_{q}_{r}";
				tile.Position = AxialToWorld(q, r, y);

				previewRoot.AddChild(tile);

				if (SavePreviewIntoScene && editedSceneRoot != null)
					tile.Owner = editedSceneRoot;
			}
		}
	}

	private void ClearPreview()
	{
		if (!Engine.IsEditorHint())
			return;

		var previewRoot = GetNodeOrNull<Node3D>(PreviewRootName);
		if (previewRoot == null)
			return;

		foreach (Node child in previewRoot.GetChildren())
		{
			previewRoot.RemoveChild(child);
			child.QueueFree();
		}
	}

	private Vector3 AxialToWorld(int q, int r, float y)
	{
		// flat-top hex
		float x = HexRadius * 1.5f * q;
		float z = HexRadius * SQRT3 * (r + q * 0.5f);
		return new Vector3(x, y, z);
	}

	private static int HexDistanceFromOrigin(int q, int r)
	{
		int s = -q - r;
		return (Math.Abs(q) + Math.Abs(r) + Math.Abs(s)) / 2;
	}
}