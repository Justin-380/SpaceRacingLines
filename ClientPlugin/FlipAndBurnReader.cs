
using System;
using System.Reflection;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRageMath;

namespace ClientPlugin;

public static class FlipAndBurnReader
{
    private static Type controllerType;
    private static MethodInfo getAsMethod;

    private static FieldInfo velocityField;
    private static FieldInfo stateField;

    private static PropertyInfo syncValueProperty;

    private static bool initialized;

    private static void Initialize(object gameLogic)
    {
        if (initialized)
            return;

        //initialized = true;

        // Find Flip and Burn's SpeedController type.
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            controllerType = assembly.GetType(
                "FlipAndBurn.SpeedController",
                false
            );

            if (controllerType != null)
                break;
        }

        if (controllerType == null)
            return;

        // Find the generic GetAs<T>() method.
        Type gameLogicType = gameLogic.GetType();

        foreach (MethodInfo method in gameLogicType.GetMethods(
                     BindingFlags.Public |
                     BindingFlags.NonPublic |
                     BindingFlags.Instance))
        {
            if (method.Name == "GetAs" &&
                method.IsGenericMethodDefinition &&
                method.GetGenericArguments().Length == 1 &&
                method.GetParameters().Length == 0)
            {
                getAsMethod = method.MakeGenericMethod(controllerType);
                if (getAsMethod == null)
                    return;

                initialized = true;
                break;
            }
        }

        velocityField = controllerType.GetField("Velocity");
        stateField = controllerType.GetField("State");

        if (velocityField != null)
        {
            syncValueProperty =
                velocityField.FieldType.GetProperty("Value");
        }
    }

    public static bool TryGetVelocity(
        IMyCubeGrid grid,
        out Vector3D velocity)
    {
        velocity = Vector3D.Zero;

        if (grid == null || grid.GameLogic == null)
            return false;

        Initialize(grid.GameLogic);

        if (controllerType == null ||
            getAsMethod == null ||
            velocityField == null ||
            stateField == null ||
            syncValueProperty == null)
        {
            return false;
        }

        try
        {
            // Retrieve Flip and Burn's SpeedController.
            object controller =
                getAsMethod.Invoke(grid.GameLogic, null);

            if (controller == null)
                return false;

            // Only use the mod's velocity in high-speed mode.
            object stateSync = stateField.GetValue(controller);

            object state =
                stateSync.GetType()
                    .GetProperty("Value")
                    ?.GetValue(stateSync);

            if (state?.ToString() != "HighSpeed")
                return false;

            // Retrieve the synchronized velocity.
            object velocitySync =
                velocityField.GetValue(controller);

            object velocityValue =
                syncValueProperty.GetValue(velocitySync);

            if (velocityValue is not Vector3 modVelocity)
                return false;

            velocity = new Vector3D(
                modVelocity.X,
                modVelocity.Y,
                modVelocity.Z
            );

            return true;
        }
        catch
        {
            // If reflection fails, let the caller use normal velocity.
            return false;
        }
    }
}
