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
    private const float PredictionTime = 300f;
    private const float SegmentTime = PredictionTime / TrajectorySegments;
    private const int RefreshIntervalMs = 250;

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

    // velocity fix
    private Vector3D previousPosition;
    private int previousPositionTime;
    private bool hasPreviousPosition;
    private Vector3D measuredVelocity;
    private bool hasMeasuredVelocity;
    private const int VelocityMeasurementIntervalMs = 100;

    private double measuredSpeed;
    private double reportedSpeed;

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
        // Make sure we're in a world and physics is available
        if (MyAPIGateway.Session == null ||
            MyAPIGateway.Physics == null)
        {
            hasTrajectory = false;
            hasPlanetIndicator = false;
            lastGrid = null;
            return;
        }

        // Get currently controlled entity
        var controlled = MyAPIGateway.Session.ControlledObject;

        if (controlled == null)
            return;

        var entity = controlled.Entity;

        if (entity == null)
            return;

        // Find the grid containing the controlled entity
        while (entity != null && entity is not IMyCubeGrid)
        {
            entity = entity.Parent;
        }

        if (entity is not IMyCubeGrid grid)
            return;

        // Get the game's reported velocity.
        Vector3 velocity = grid.LinearVelocity;
        reportedSpeed = velocity.Length();

        // Current ship position.
        Vector3D currentPosition = grid.WorldAABB.Center;

        // Timing and grid tracking.
        int currentTime = Environment.TickCount;
        bool gridChanged = !ReferenceEquals(grid, lastGrid);

        // Reset measurements when changing ships.
        if (gridChanged)
        {
            hasPreviousPosition = false;
            hasMeasuredVelocity = false;
        }

        // Measure actual movement using the grid's world position.
        Vector3D diagnosticPosition = currentPosition;

        if (!hasPreviousPosition)
        {
            previousPosition = diagnosticPosition;
            previousPositionTime = currentTime;
            hasPreviousPosition = true;
        }
        else
        {
            double elapsed =
                unchecked(currentTime - previousPositionTime) / 1000.0;

            if (elapsed >= VelocityMeasurementIntervalMs / 1000.0)
            {
                measuredVelocity =
                    (diagnosticPosition - previousPosition) / elapsed;

                measuredSpeed = measuredVelocity.Length();

                previousPosition = diagnosticPosition;
                previousPositionTime = currentTime;

                hasMeasuredVelocity = true;
            }
        }

        // Select the velocity used by the predictor.
        Vector3D predictionVelocity = hasMeasuredVelocity
            ? measuredVelocity
            : new Vector3D(velocity.X, velocity.Y, velocity.Z);

        // Ignore stationary ships.
        if (predictionVelocity.LengthSquared() < 0.25)
        {
            hasTrajectory = false;
            hasPlanetIndicator = false;
            return;
        }

        bool shouldRecalculate =
            !hasTrajectory ||
            gridChanged ||
            unchecked(currentTime - lastCalculationTime) >= RefreshIntervalMs;

        // Calculate trajectory if necessary
        if (shouldRecalculate)
        {
            Vector3D position = currentPosition;
            Vector3D currentVelocity = predictionVelocity;

            trajectoryPoints[0] = position;

            // Initial natural gravity
            Vector3D gravity =
                MyAPIGateway.Physics.CalculateNaturalGravityAt(
                    position,
                    out _
                );

            // Simulate the next 300 seconds
            for (int i = 1; i <= TrajectorySegments; i++)
            {
                // Velocity Verlet integration
                Vector3D nextPosition =
                    position +
                    currentVelocity * SegmentTime +
                    gravity * (0.5 * SegmentTime * SegmentTime);

                // Calculate gravity at predicted position
                Vector3D nextGravity =
                    MyAPIGateway.Physics.CalculateNaturalGravityAt(
                        nextPosition,
                        out _
                    );

                // Update velocity using average acceleration
                Vector3D nextVelocity =
                    currentVelocity +
                    (gravity + nextGravity) * (0.5 * SegmentTime);

                // Store predicted position
                trajectoryPoints[i] = nextPosition;

                // Advance simulation
                position = nextPosition;
                currentVelocity = nextVelocity;
                gravity = nextGravity;
            }

            // Remember calculation state
            lastGrid = grid;
            lastCalculationTime = currentTime;
            hasTrajectory = true;

            UpdatePlanetIndicator();
        }

        if (!hasTrajectory)
            return;

        // Keep the cached trajectory attached to the ship
        Vector3D offset = currentPosition - trajectoryPoints[0];

        // Draw all trajectory segments
        for (int i = 0; i < TrajectorySegments; i++)
        {
            Vector3D start = trajectoryPoints[i] + offset;
            Vector3D end = trajectoryPoints[i + 1] + offset;

            Vector3D segment = end - start;

            double length = segment.Length();

            if (length < 0.01)
                continue;

            Vector3 direction = segment / length;

            // float lineWidth = 0.5f + (i * 0.2f);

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

        // Draw the planet-to-trajectory distance indicator.
        if (hasPlanetIndicator)
        {
            // Apply the same position offset as the cached trajectory.
            Vector3D closestPoint =
                closestTrajectoryPoint + offset;

            Vector3D indicator =
                closestPoint - planetCenter;

            double distance = indicator.Length();

            if (distance > 0.01)
            {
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
        }

        // Start a new diagnostic display frame.
        DebugDisplay.BeginFrame();

        // Draw velocity diagnostics.
        DebugDisplay.DrawText(
            $"Reported speed: {reportedSpeed:F2} m/s",
            Color.White
        );

        DebugDisplay.DrawText(
            $"Measured speed: {measuredSpeed:F2} m/s",
            Color.White
        );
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

        // Load the planets once, when the world is available.
        if (!planetsLoaded)
        {
            entityBuffer.Clear();
            planets.Clear();

            MyAPIGateway.Entities.GetEntities(
                entityBuffer,
                entity => entity is MyPlanet
            );

            foreach (IMyEntity entity in entityBuffer)
            {
                if (entity is MyPlanet planet)
                    planets.Add(planet);
            }

            entityBuffer.Clear();
            planetsLoaded = true;
        }

        double bestDistanceSquared = double.MaxValue;

        // Check every cached planet.
        foreach (MyPlanet planet in planets)
        {
            if (planet == null || planet.MarkedForClose)
                continue;

            Vector3D center = planet.PositionComp.GetPosition();

            // Check every segment of the predicted trajectory.
            for (int i = 0; i < TrajectorySegments; i++)
            {
                Vector3D a = trajectoryPoints[i];
                Vector3D b = trajectoryPoints[i + 1];

                Vector3D segment = b - a;
                Vector3D toCenter = center - a;

                double segmentLengthSquared =
                    segment.LengthSquared();

                if (segmentLengthSquared < 0.0001)
                    continue;

                // Find the closest point on this segment.
                double t = Vector3D.Dot(toCenter, segment)
                    / segmentLengthSquared;

                t = MathHelper.Clamp(t, 0.0, 1.0);

                Vector3D closestPoint = a + segment * t;

                double distanceSquared =
                    Vector3D.DistanceSquared(center, closestPoint);

                // Keep the closest planet/trajectory combination.
                if (distanceSquared < bestDistanceSquared)
                {
                    bestDistanceSquared = distanceSquared;

                    planetCenter = center;
                    closestTrajectoryPoint = closestPoint;

                    hasPlanetIndicator = true;
                }
            }
        }
    }
}
