using System.Reflection;
using ClientPlugin.Settings;
using ClientPlugin.Settings.Layouts;
using HarmonyLib;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage.Plugins;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.ModAPI;
using VRage.Utils;
using VRageMath;
using VRageRender;
using System;
using System.Collections.Generic;
using Sandbox.Game.Entities;
using VRage.ModAPI;
using VRage.Utils;

// Define assembly version when compiled by Pulsar
#if !LOCAL_BUILD
[assembly: AssemblyVersion("0.1.0")]
[assembly: AssemblyFileVersion("0.1.0")]

#endif
namespace ClientPlugin;

// ReSharper disable once UnusedType.Global
public class Plugin : IPlugin
{
    public const string Name = "ClientPluginTemplate";
    public static Plugin Instance { get; private set; }
    private SettingsGenerator settingsGenerator;

    // Trajectory prediction settings
    private const int TrajectorySegments = 60;
    private const float PredictionTime = 120f;
    private const float SegmentTime = PredictionTime / TrajectorySegments;
    private const int RefreshIntervalMs = 250;
    private const int safeAltitude = 500;

    // Cached trajectory positions
    private readonly Vector3D[] trajectoryPoints =
        new Vector3D[TrajectorySegments + 1];

    private IMyCubeGrid lastGrid;
    private int lastCalculationTime;
    private bool hasTrajectory;

    // Planet cache
    private readonly HashSet<IMyEntity> entityBuffer =
        new HashSet<IMyEntity>();

    private readonly List<MyPlanet> planets =
        new List<MyPlanet>();

    private bool planetsLoaded;

    // Perpendicular distance indicator
    private Vector3D planetCenter;
    private Vector3D closestTrajectoryPoint;
    private bool hasPlanetIndicator;
    private Vector3D shipVelocity;

    // closest approach
    private double closestApproachAltitude;
    private double closestApproachTime;
    private MyPlanet closestApproachPlanet;

    // Indicator appearance
    private static readonly MyStringId IndicatorMaterial =
        MyStringId.GetOrCompute("WeaponLaser");

    private const float IndicatorWidth = 6f;

    private static readonly MyStringId TrajectoryMaterial =
        MyStringId.GetOrCompute("WeaponLaser");

    [System.Runtime.CompilerServices.MethodImpl(
        System.Runtime.CompilerServices.MethodImplOptions.NoInlining
    )]
    public void Init(object gameInstance)
    {
        Instance = this;
        Instance.settingsGenerator = new SettingsGenerator();

        // TODO: Put your one time initialization code here.

        // OpenConfigDialog();

        var harmony = new Harmony(Name);
        harmony.PatchAll(Assembly.GetExecutingAssembly());
    }

    public void Dispose()
    {
        // TODO: Save state and close resources here, called when the game exits (not guaranteed!)
        // IMPORTANT: Do NOT call harmony.UnpatchAll() here! It may break other plugins.

        Instance = null;
    }

    public void Update()
    {
        // Make sure we're in a world and physics is available.
        if (MyAPIGateway.Session == null ||
            MyAPIGateway.Physics == null)
        {
            hasTrajectory = false;
            hasPlanetIndicator = false;
            lastGrid = null;
            return;
        }

        // Find the ship currently being controlled.
        if (!TryGetControlledGrid(out IMyCubeGrid grid))
            return;
        
        Vector3D currentPosition = grid.WorldAABB.Center;

        int currentTime = Environment.TickCount;

        // Update our velocity measurement.
        if (!UpdateVelocityMeasurement(grid))
        {
            hasTrajectory = false;
            hasPlanetIndicator = false;
            return;
        }

        bool gridChanged = !ReferenceEquals(grid, lastGrid);

        // Recalculate the trajectory when necessary.
        bool shouldRecalculate =
            !hasTrajectory ||
            gridChanged ||
            unchecked(currentTime - lastCalculationTime) >= RefreshIntervalMs;

        if (shouldRecalculate)
        {
            CalculateTrajectory(
                grid,
                currentPosition,
                currentTime
            );
        }

        if (!hasTrajectory)
            return;

        // Keep the cached trajectory attached to the ship.
        Vector3D offset = currentPosition - trajectoryPoints[0];

        // Draw everything.
        DrawTrajectory(offset);
        DrawPlanetIndicator(offset);
        DrawDiagnostics();
    }

    // ReSharper disable once UnusedMember.Global
    public void OpenConfigDialog()
    {
        Instance.settingsGenerator.SetLayout<Simple>();
        MyGuiSandbox.AddScreen(Instance.settingsGenerator.Dialog);
    }

    //TODO: Uncomment and use this method to load asset files
    /*public void LoadAssets(string folder)
    {

    }*/

    private void UpdatePlanetIndicator()
    {
        hasPlanetIndicator = false;
        closestApproachPlanet = null;

        double minimumAltitude = double.MaxValue;

        // Load planets if they haven't been loaded yet.
        if (!planetsLoaded)
        {
            entityBuffer.Clear();

            MyAPIGateway.Entities.GetEntities(
                entityBuffer,
                entity => entity is MyPlanet
            );

            planets.Clear();

            foreach (IMyEntity entity in entityBuffer)
            {
                if (entity is MyPlanet planet)
                {
                    planets.Add(planet);
                }
            }

            planetsLoaded = true;
        }

        // Check every planet.
        foreach (MyPlanet planet in planets)
        {
            Vector3D center = planet.PositionComp.GetPosition();

            // Check every trajectory segment.
            for (int i = 1; i <= TrajectorySegments; i++)
            {
                Vector3D start = trajectoryPoints[i - 1];
                Vector3D end = trajectoryPoints[i];

                Vector3D segment = end - start;

                double segmentLengthSquared = segment.LengthSquared();

                if (segmentLengthSquared < 0.0001)
                    continue;

                // Find the closest point on this segment
                // to the planet's centre.
                double t = Vector3D.Dot(center - start, segment)
                        / segmentLengthSquared;

                // Keep the point inside the segment.
                t = MathHelper.Clamp(t, 0.0, 1.0);

                Vector3D candidatePoint = start + segment * t;

                // Calculate actual height above the planet's surface.
                double altitude =
                    planet.GetHeightFromSurface(candidatePoint);

                // Is this the closest approach so far?
                if (altitude < minimumAltitude)
                {
                    minimumAltitude = altitude;

                    closestTrajectoryPoint = candidatePoint;
                    planetCenter = center;

                    closestApproachAltitude = altitude;

                    closestApproachTime =
                        ((i - 1) + t) * SegmentTime;

                    closestApproachPlanet = planet;

                    hasPlanetIndicator = true;
                }
            }
        }

        if (!hasPlanetIndicator)
        {
            closestApproachAltitude = 0;
            closestApproachTime = 0;
            closestApproachPlanet = null;
        }
    }

    private bool TryGetControlledGrid(out IMyCubeGrid grid)
    {
        grid = null;

        var controlled = MyAPIGateway.Session.ControlledObject;

        if (controlled == null)
            return false;

        var entity = controlled.Entity;

        if (entity == null)
            return false;

        // Find the grid containing the controlled entity.
        while (entity != null && entity is not IMyCubeGrid)
        {
            entity = entity.Parent;
        }

        if (entity is not IMyCubeGrid foundGrid)
            return false;

        grid = foundGrid;
        return true;
    }

    private bool UpdateVelocityMeasurement(IMyCubeGrid grid)
    {
        // First, try to retrieve Flip and Burn's actual velocity.
        if (FlipAndBurnReader.TryGetVelocity(grid, out Vector3D modVelocity))
        {
            shipVelocity = modVelocity;
        }
        else
        {
            // else just use the basic SE velocity
            shipVelocity = grid.LinearVelocity;
        }

        // Ignore stationary ships.
        return shipVelocity.LengthSquared() >= 0.25;
    }

    private void CalculateTrajectory(
        IMyCubeGrid grid,
        Vector3D currentPosition,
        int currentTime)
    {
        Vector3D position = currentPosition;
        Vector3D currentVelocity = shipVelocity;

        trajectoryPoints[0] = position;

        // Initial natural gravity.
        Vector3D gravity =
            MyAPIGateway.Physics.CalculateNaturalGravityAt(
                position,
                out _
            );

        // Simulate the predicted trajectory.
        for (int i = 1; i <= TrajectorySegments; i++)
        {
            // Velocity Verlet integration.
            Vector3D nextPosition =
                position +
                currentVelocity * SegmentTime +
                gravity * (0.5 * SegmentTime * SegmentTime);

            // Calculate gravity at predicted position.
            Vector3D nextGravity =
                MyAPIGateway.Physics.CalculateNaturalGravityAt(
                    nextPosition,
                    out _
                );

            // Update velocity using average acceleration.
            Vector3D nextVelocity =
                currentVelocity +
                (gravity + nextGravity) * (0.5 * SegmentTime);

            // Store predicted position.
            trajectoryPoints[i] = nextPosition;

            // Advance simulation.
            position = nextPosition;
            currentVelocity = nextVelocity;
            gravity = nextGravity;
        }

        // Remember calculation state.
        lastGrid = grid;
        lastCalculationTime = currentTime;
        hasTrajectory = true;

        // Update planetary closest approach.
        UpdatePlanetIndicator();
    }

    private void DrawTrajectory(Vector3D offset)
    {
        for (int i = 0; i < TrajectorySegments; i++)
        {
            Vector3D start = trajectoryPoints[i] + offset;
            Vector3D end = trajectoryPoints[i + 1] + offset;

            Vector3D segment = end - start;

            double length = segment.Length();

            if (length < 0.01)
                continue;

            Vector3 direction = segment / length;

            MyTransparentGeometry.AddLineBillboard(
                TrajectoryMaterial,
                new Vector4(1f, 0f, 0f, 1f),
                start,
                direction,
                (float)length,
                IndicatorWidth,
                MyBillboard.BlendTypeEnum.Standard
            );
        }
    }

    private void DrawPlanetIndicator(Vector3D offset)
    {
        if (!hasPlanetIndicator)
            return;

        // Apply the same position offset as the cached trajectory.
        Vector3D closestPoint =
            closestTrajectoryPoint + offset;

        Vector3D indicator =
            closestPoint - planetCenter;

        double distance = indicator.Length();

        if (distance < 0.01)
            return;

        Vector3 direction = indicator / distance;

        MyTransparentGeometry.AddLineBillboard(
            IndicatorMaterial,
            new Vector4(1f, 1f, 1f, 1f),
            planetCenter,
            direction,
            (float)distance,
            IndicatorWidth,
            MyBillboard.BlendTypeEnum.Standard
        );
    }

    private void DrawDiagnostics()
    {
        DebugDisplay.BeginFrame();

        DebugDisplay.DrawText(
            $"shipVelocity: {shipVelocity.Length():F2} m/s",
            Color.White
        );
    }

}
