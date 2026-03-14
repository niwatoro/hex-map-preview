using Godot;
using System.Collections.Generic;

public partial class HexMovementPreview : Node3D
{
	[ExportGroup("Tiles")]
	[Export] public PackedScene LandTileScene { get; set; }
	[Export] public PackedScene SeaTileScene { get; set; }

	[ExportGroup("Map Size")]
	[Export] public int LandRadius { get; set; } = 3;
	[Export] public int SeaThickness { get; set; } = 2;

	[ExportGroup("Layout")]
	[Export] public float HexRadius { get; set; } = 1.0f;
	[Export] public float LandElevationY { get; set; } = 0.0f;
	[Export] public float SeaElevationY { get; set; } = 0.0f;

	[ExportGroup("Movement")]
	[Export(PropertyHint.Range, "0.5,12.0,0.1")] public float MoveSpeed { get; set; } = 4.0f;

	private const float SQRT3 = 1.7320508f;
	private static readonly Vector2I[] NeighborDirections =
	{
		new Vector2I(1, 0),
		new Vector2I(1, -1),
		new Vector2I(0, -1),
		new Vector2I(-1, 0),
		new Vector2I(-1, 1),
		new Vector2I(0, 1)
	};

	private readonly Dictionary<Vector2I, CellData> _cells = new();
	private readonly Queue<MovementStep> _movementQueue = new();

	private Node3D _mapRoot;
	private Node3D _markerRoot;
	private Node3D _characterRoot;
	private Camera3D _camera;
	private MeshInstance3D _hoverMarker;
	private MeshInstance3D _targetMarker;
	private Label _infoLabel;
	private Vector2I _currentCell = Vector2I.Zero;
	private Vector2I? _hoverCell;
	private Vector2I? _targetCell;
	private MovementStep? _activeStep;

	private sealed class CellData
	{
		public CellData(bool isLand, Node3D root)
		{
			IsLand = isLand;
			Root = root;
		}

		public bool IsLand { get; }
		public Node3D Root { get; }
	}

	private readonly struct MovementStep
	{
		public MovementStep(Vector2I cell, Vector3 worldPosition)
		{
			Cell = cell;
			WorldPosition = worldPosition;
		}

		public Vector2I Cell { get; }
		public Vector3 WorldPosition { get; }
	}

	public override void _Ready()
	{
		EnsureSceneScaffold();
		GenerateMap();
		CreateMarkers();
		CreateCharacter();
		RefreshCamera();
		EnsureHud();
		UpdateHud();
	}

	public override void _UnhandledInput(InputEvent @event)
	{
		if (_camera == null)
			return;

		switch (@event)
		{
			case InputEventMouseMotion motion:
				UpdateHoverFromScreen(motion.Position);
				break;
			case InputEventMouseButton button:
				UpdateHoverFromScreen(button.Position);
				if (button.ButtonIndex == MouseButton.Left && button.Pressed && !_hoverCell.HasValue)
					ClearTarget();
				if (button.ButtonIndex == MouseButton.Left && button.Pressed && _hoverCell.HasValue)
					MoveCharacterTo(_hoverCell.Value);
				break;
		}
	}

	public override void _Process(double delta)
	{
		if (!_activeStep.HasValue || _characterRoot == null)
			return;

		var step = _activeStep.Value;
		Vector3 currentPosition = _characterRoot.GlobalPosition;
		Vector3 nextPosition = currentPosition.MoveToward(step.WorldPosition, MoveSpeed * (float)delta);
		Vector3 travel = nextPosition - currentPosition;

		_characterRoot.GlobalPosition = nextPosition;

		if (travel.LengthSquared() > 0.0001f)
		{
			float yaw = Mathf.Atan2(travel.X, travel.Z);
			_characterRoot.Rotation = new Vector3(0.0f, yaw, 0.0f);
		}

		if (nextPosition.IsEqualApprox(step.WorldPosition))
		{
			_currentCell = step.Cell;
			AdvanceMovement();
			UpdateHud();
		}
	}

	private void EnsureSceneScaffold()
	{
		_mapRoot = GetNodeOrNull<Node3D>("MapRoot");
		if (_mapRoot == null)
		{
			_mapRoot = new Node3D { Name = "MapRoot" };
			AddChild(_mapRoot);
		}

		_markerRoot = GetNodeOrNull<Node3D>("MarkerRoot");
		if (_markerRoot == null)
		{
			_markerRoot = new Node3D { Name = "MarkerRoot" };
			AddChild(_markerRoot);
		}

		_characterRoot = GetNodeOrNull<Node3D>("CharacterRoot");
		if (_characterRoot == null)
		{
			_characterRoot = new Node3D { Name = "CharacterRoot" };
			AddChild(_characterRoot);
		}

		_camera = GetNodeOrNull<Camera3D>("Camera3D");
		if (_camera == null)
		{
			_camera = new Camera3D
			{
				Name = "Camera3D",
				Current = true,
				Fov = 45.0f,
				Near = 0.1f,
				Far = 200.0f
			};
			AddChild(_camera);
		}
		_camera.Current = true;

		if (GetNodeOrNull<DirectionalLight3D>("Sun") == null)
		{
			var sun = new DirectionalLight3D
			{
				Name = "Sun",
				LightEnergy = 1.75f,
				RotationDegrees = new Vector3(-55.0f, 35.0f, 0.0f)
			};
			AddChild(sun);
		}

		if (GetNodeOrNull<WorldEnvironment>("WorldEnvironment") == null)
		{
			var skyMaterial = new ProceduralSkyMaterial
			{
				SkyTopColor = new Color("5d7fa5"),
				SkyHorizonColor = new Color("d9ecff"),
				GroundBottomColor = new Color("172630"),
				GroundHorizonColor = new Color("50606f")
			};
			var sky = new Sky
			{
				SkyMaterial = skyMaterial
			};
			var environment = new Environment
			{
				BackgroundMode = Environment.BGMode.Sky,
				Sky = sky,
				AmbientLightSource = Environment.AmbientSource.Sky,
				AmbientLightSkyContribution = 0.6f,
				TonemapMode = Environment.ToneMapper.Linear
			};
			var worldEnvironment = new WorldEnvironment
			{
				Name = "WorldEnvironment",
				Environment = environment
			};
			AddChild(worldEnvironment);
		}
	}

	private void GenerateMap()
	{
		foreach (Node child in _mapRoot.GetChildren())
		{
			_mapRoot.RemoveChild(child);
			child.QueueFree();
		}

		_cells.Clear();

		int totalRadius = LandRadius + SeaThickness;
		for (int q = -totalRadius; q <= totalRadius; q++)
		{
			int rMin = System.Math.Max(-totalRadius, -q - totalRadius);
			int rMax = System.Math.Min(totalRadius, -q + totalRadius);

			for (int r = rMin; r <= rMax; r++)
			{
				Vector2I cell = new(q, r);
				bool isLand = HexDistanceFromOrigin(q, r) <= LandRadius;
				PackedScene tileScene = isLand ? LandTileScene : SeaTileScene;

				if (tileScene == null)
					continue;

				var cellRoot = new Node3D
				{
					Name = $"{(isLand ? "Land" : "Sea")}_{q}_{r}",
					Position = AxialToWorld(q, r, isLand ? LandElevationY : SeaElevationY)
				};

				var tile = tileScene.Instantiate<Node3D>();
				cellRoot.AddChild(tile);
				_mapRoot.AddChild(cellRoot);
				_cells[cell] = new CellData(isLand, cellRoot);
			}
		}

		if (!_cells.TryGetValue(_currentCell, out var currentCellData) || !currentCellData.IsLand)
			_currentCell = Vector2I.Zero;
	}

	private void CreateMarkers()
	{
		foreach (Node child in _markerRoot.GetChildren())
		{
			_markerRoot.RemoveChild(child);
			child.QueueFree();
		}

		_hoverMarker = CreateHexMarker("HoverMarker", new Color(0.98f, 0.86f, 0.31f, 0.45f));
		_targetMarker = CreateHexMarker("TargetMarker", new Color(0.20f, 0.85f, 0.52f, 0.50f));
	}

	private MeshInstance3D CreateHexMarker(string name, Color color)
	{
		var mesh = new CylinderMesh
		{
			Height = 0.05f,
			TopRadius = HexRadius * 0.65f,
			BottomRadius = HexRadius * 0.65f,
			RadialSegments = 6
		};

		var material = new StandardMaterial3D
		{
			AlbedoColor = color,
			Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
			ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
		};

		var marker = new MeshInstance3D
		{
			Name = name,
			Mesh = mesh,
			MaterialOverride = material,
			CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
			Visible = false,
			RotationDegrees = new Vector3(0.0f, 30.0f, 0.0f)
		};

		_markerRoot.AddChild(marker);
		return marker;
	}

	private void CreateCharacter()
	{
		foreach (Node child in _characterRoot.GetChildren())
		{
			_characterRoot.RemoveChild(child);
			child.QueueFree();
		}

		var body = new MeshInstance3D
		{
			Name = "Body",
			Mesh = new CapsuleMesh
			{
				Radius = HexRadius * 0.22f,
				Height = HexRadius * 0.9f
			},
			Position = new Vector3(0.0f, HexRadius * 0.45f, 0.0f)
		};

		body.MaterialOverride = new StandardMaterial3D
		{
			AlbedoColor = new Color("e36a3f"),
			Roughness = 0.35f
		};

		var baseDisc = new MeshInstance3D
		{
			Name = "BaseDisc",
			Mesh = new CylinderMesh
			{
				Height = 0.06f,
				TopRadius = HexRadius * 0.18f,
				BottomRadius = HexRadius * 0.18f
			},
			Position = new Vector3(0.0f, 0.03f, 0.0f)
		};

		baseDisc.MaterialOverride = new StandardMaterial3D
		{
			AlbedoColor = new Color("3d2a1f"),
			Roughness = 0.8f
		};

		_characterRoot.AddChild(body);
		_characterRoot.AddChild(baseDisc);
		_characterRoot.GlobalPosition = GetCellCenter(_currentCell);
	}

	private void RefreshCamera()
	{
		float totalRadius = (LandRadius + SeaThickness + 2) * HexRadius;
		_camera.GlobalPosition = new Vector3(0.0f, totalRadius * 3.4f, totalRadius * 2.4f);
		_camera.LookAt(new Vector3(0.0f, LandElevationY, 0.0f), Vector3.Up);
	}

	private void EnsureHud()
	{
		var hudLayer = GetNodeOrNull<CanvasLayer>("Hud");
		if (hudLayer == null)
		{
			hudLayer = new CanvasLayer
			{
				Name = "Hud"
			};
			AddChild(hudLayer);
		}

		var background = hudLayer.GetNodeOrNull<ColorRect>("HudBackground");
		if (background == null)
		{
			background = new ColorRect
			{
				Name = "HudBackground",
				Color = new Color(0.06f, 0.08f, 0.11f, 0.78f),
				Position = new Vector2(16.0f, 16.0f),
				Size = new Vector2(520.0f, 78.0f)
			};
			hudLayer.AddChild(background);
		}

		_infoLabel = hudLayer.GetNodeOrNull<Label>("InfoLabel");
		if (_infoLabel == null)
		{
			_infoLabel = new Label
			{
				Name = "InfoLabel",
				Position = new Vector2(28.0f, 28.0f),
				Size = new Vector2(490.0f, 52.0f),
				AutowrapMode = TextServer.AutowrapMode.WordSmart
			};
			_infoLabel.AddThemeColorOverride("font_color", Colors.White);
			_infoLabel.AddThemeFontSizeOverride("font_size", 17);
			hudLayer.AddChild(_infoLabel);
		}
	}

	private void UpdateHoverFromScreen(Vector2 screenPosition)
	{
		if (!TryGetLandCellAtScreen(screenPosition, out Vector2I cell))
		{
			_hoverCell = null;
			_hoverMarker.Visible = false;
			UpdateHud();
			return;
		}

		_hoverCell = cell;
		_hoverMarker.Visible = true;
		_hoverMarker.GlobalPosition = GetCellCenter(cell) + new Vector3(0.0f, 0.04f, 0.0f);
		UpdateHud();
	}

	private bool TryGetLandCellAtScreen(Vector2 screenPosition, out Vector2I cell)
	{
		cell = Vector2I.Zero;

		Vector3 rayOrigin = _camera.ProjectRayOrigin(screenPosition);
		Vector3 rayDirection = _camera.ProjectRayNormal(screenPosition);

		if (Mathf.IsZeroApprox(rayDirection.Y))
			return false;

		float distance = (LandElevationY - rayOrigin.Y) / rayDirection.Y;
		if (distance <= 0.0f)
			return false;

		Vector3 worldPosition = rayOrigin + rayDirection * distance;
		Vector2I axial = WorldToAxial(worldPosition);

		if (!_cells.TryGetValue(axial, out var cellData) || !cellData.IsLand)
			return false;

		cell = axial;
		return true;
	}

	private void MoveCharacterTo(Vector2I targetCell)
	{
		if (!_cells.TryGetValue(targetCell, out var targetData) || !targetData.IsLand)
			return;

		_targetCell = targetCell;
		_targetMarker.Visible = true;
		_targetMarker.GlobalPosition = GetCellCenter(targetCell) + new Vector3(0.0f, 0.02f, 0.0f);

		_movementQueue.Clear();
		_activeStep = null;

		Vector2I startCell = GetNearestLandCell(_characterRoot.GlobalPosition);
		Vector3 startCenter = GetCellCenter(startCell);

		if (_characterRoot.GlobalPosition.DistanceTo(startCenter) > 0.05f)
			_movementQueue.Enqueue(new MovementStep(startCell, startCenter));

		List<Vector2I> path = FindPath(startCell, targetCell);
		for (int i = 1; i < path.Count; i++)
			_movementQueue.Enqueue(new MovementStep(path[i], GetCellCenter(path[i])));

		AdvanceMovement();
		UpdateHud();
	}

	private void AdvanceMovement()
	{
		if (_movementQueue.Count == 0)
		{
			_activeStep = null;
			return;
		}

		_activeStep = _movementQueue.Dequeue();
	}

	private void ClearTarget()
	{
		_targetCell = null;
		_targetMarker.Visible = false;
		_movementQueue.Clear();
		_activeStep = null;
		UpdateHud();
	}

	private List<Vector2I> FindPath(Vector2I start, Vector2I goal)
	{
		var result = new List<Vector2I>();
		if (start == goal)
		{
			result.Add(start);
			return result;
		}

		var frontier = new Queue<Vector2I>();
		var visited = new HashSet<Vector2I> { start };
		var cameFrom = new Dictionary<Vector2I, Vector2I>();

		frontier.Enqueue(start);

		while (frontier.Count > 0)
		{
			Vector2I current = frontier.Dequeue();
			if (current == goal)
				break;

			foreach (Vector2I neighbor in GetNeighbors(current))
			{
				if (visited.Contains(neighbor))
					continue;

				if (!_cells.TryGetValue(neighbor, out var neighborData) || !neighborData.IsLand)
					continue;

				visited.Add(neighbor);
				cameFrom[neighbor] = current;
				frontier.Enqueue(neighbor);
			}
		}

		if (!visited.Contains(goal))
			return result;

		Vector2I step = goal;
		result.Add(step);

		while (step != start)
		{
			step = cameFrom[step];
			result.Add(step);
		}

		result.Reverse();
		return result;
	}

	private IEnumerable<Vector2I> GetNeighbors(Vector2I cell)
	{
		foreach (Vector2I direction in NeighborDirections)
			yield return cell + direction;
	}

	private Vector2I GetNearestLandCell(Vector3 worldPosition)
	{
		Vector2I candidate = WorldToAxial(worldPosition);
		if (_cells.TryGetValue(candidate, out var cellData) && cellData.IsLand)
			return candidate;

		return _currentCell;
	}

	private void UpdateHud()
	{
		if (_infoLabel == null)
			return;

		string hoverText = _hoverCell.HasValue ? FormatCell(_hoverCell.Value) : "-";
		string targetText = _targetCell.HasValue ? FormatCell(_targetCell.Value) : "-";
		string stateText = _activeStep.HasValue ? "移動中" : "待機";

		_infoLabel.Text =
			$"左クリックで移動先セルを指定 | 現在 {FormatCell(_currentCell)} | ホバー {hoverText}\n" +
			$"目標 {targetText} | 状態 {stateText} | 海セルは選択できません";
	}

	private static string FormatCell(Vector2I cell)
	{
		return $"({cell.X}, {cell.Y})";
	}

	private Vector3 GetCellCenter(Vector2I cell)
	{
		return AxialToWorld(cell.X, cell.Y, LandElevationY);
	}

	private Vector3 AxialToWorld(int q, int r, float y)
	{
		float x = HexRadius * 1.5f * q;
		float z = HexRadius * SQRT3 * (r + q * 0.5f);
		return new Vector3(x, y, z);
	}

	private Vector2I WorldToAxial(Vector3 world)
	{
		float q = (2.0f / 3.0f * world.X) / HexRadius;
		float r = ((-1.0f / 3.0f * world.X) + (SQRT3 / 3.0f * world.Z)) / HexRadius;
		return CubeRound(q, r);
	}

	private static Vector2I CubeRound(float q, float r)
	{
		float s = -q - r;

		int roundedQ = Mathf.RoundToInt(q);
		int roundedR = Mathf.RoundToInt(r);
		int roundedS = Mathf.RoundToInt(s);

		float qDiff = Mathf.Abs(roundedQ - q);
		float rDiff = Mathf.Abs(roundedR - r);
		float sDiff = Mathf.Abs(roundedS - s);

		if (qDiff > rDiff && qDiff > sDiff)
			roundedQ = -roundedR - roundedS;
		else if (rDiff > sDiff)
			roundedR = -roundedQ - roundedS;

		return new Vector2I(roundedQ, roundedR);
	}

	private static int HexDistanceFromOrigin(int q, int r)
	{
		int s = -q - r;
		return (System.Math.Abs(q) + System.Math.Abs(r) + System.Math.Abs(s)) / 2;
	}
}
