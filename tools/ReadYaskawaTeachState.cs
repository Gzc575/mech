using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using YMConnect;

internal static class ReadYaskawaTeachState
{
    static void Check(StatusInfo status)
    {
        if (status.StatusCode != 0)
            throw new InvalidOperationException(status.Message + " (" + status.StatusCode + ")");
    }

    static int Main(string[] args)
    {
        MotomanController controller = null;
        try
        {
            bool stream = args.Length == 2 && args[1] == "--stream";
            if (args.Length != 1 && !stream || !IPAddress.TryParse(args[0], out IPAddress address)
                || address.AddressFamily != AddressFamily.InterNetwork)
                throw new ArgumentException("Expected a controller IPv4 address.");
            controller = MotomanController.OpenConnection(address.ToString(), out StatusInfo status, 500, 2, false);
            Check(status);
            if (controller == null) throw new InvalidOperationException("Controller connection unavailable.");

            Check(controller.Status.ReadSystemInformation(SystemInfoId.R1, out var info));
            var model = Regex.Replace(info.ModelName.ToUpperInvariant(), "[^A-Z0-9]", "");
            if (!Regex.IsMatch(model, @"\A(?:GP12|(?:YR)?106VXH12A00|106VXH12A0GP)\z"))
                throw new InvalidOperationException("R1 is not the supported GP12 model: " + info.ModelName);

            do
            {
                string request = stream ? Console.ReadLine() : "";
                if (request == null) break;
                byte? tool = null;
                if (request.Length > 0)
                {
                    if (!byte.TryParse(request, NumberStyles.None, CultureInfo.InvariantCulture, out byte number) || number > 63)
                        throw new ArgumentException("Expected a tool number between 0 and 63.");
                    tool = number;
                }
                ReadPose(controller, tool);
            } while (stream);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetBaseException().Message);
            return 1;
        }
        finally
        {
            if (controller != null) controller.CloseConnection();
        }
    }

    static void ReadPose(MotomanController controller, byte? tool)
    {
        Check(controller.ControlGroup.ReadPositionData(ControlGroupId.R1, CoordinateType.Angle, 0, 0, out var position));
        var axes = position.AxisData;
        if (position.CoordinateType != CoordinateType.Angle || axes == null || axes.Length != 8 ||
            axes.Any(value => !double.IsFinite(value)) || axes.Skip(6).Any(value => Math.Abs(value) > 1e-6))
            throw new InvalidOperationException("Controller did not return the expected six-axis angles.");
        var joints = Format(axes);
        if (tool.HasValue)
        {
            Check(controller.ControlGroup.ReadPositionData(ControlGroupId.R1, CoordinateType.BaseCoordinate, 0, tool.Value, out var tcp));
            if (tcp.CoordinateType != CoordinateType.BaseCoordinate || tcp.ToolNumber != tool.Value ||
                tcp.AxisData == null || tcp.AxisData.Length != 8 || tcp.AxisData.Any(value => !double.IsFinite(value)))
                throw new InvalidOperationException("Controller returned a different tool or coordinate frame.");
            Console.WriteLine("{\"joints\":" + joints + ",\"tcp\":" + Format(tcp.AxisData) + "}");
        }
        else Console.WriteLine(joints);
        Console.Out.Flush();
    }

    static string Format(double[] axes)
    {
        return "[" + string.Join(",", axes.Take(6).Select(value => value.ToString("R", CultureInfo.InvariantCulture))) + "]";
    }
}

