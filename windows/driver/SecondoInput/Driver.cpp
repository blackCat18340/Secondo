#include <windows.h>
#include <limits.h>
#include <wdf.h>
#include <hidport.h>

namespace
{
    constexpr UCHAR MouseReportId = 1;
    constexpr UCHAR ControlReportId = 4;
    constexpr USHORT VendorId = 0x5342;
    constexpr USHORT ProductId = 0x0001;
    constexpr USHORT DeviceVersion = 0x0100;

    const UCHAR ReportDescriptor[] =
    {
        0x05, 0x01,
        0x09, 0x02,
        0xA1, 0x01,
        0x85, MouseReportId,
        0x09, 0x01,
        0xA1, 0x00,
        0x05, 0x09,
        0x19, 0x01,
        0x29, 0x05,
        0x15, 0x00,
        0x25, 0x01,
        0x75, 0x01,
        0x95, 0x05,
        0x81, 0x02,
        0x75, 0x03,
        0x95, 0x01,
        0x81, 0x03,
        0x05, 0x01,
        0x09, 0x30,
        0x09, 0x31,
        0x16, 0x01, 0x80,
        0x26, 0xFF, 0x7F,
        0x75, 0x10,
        0x95, 0x02,
        0x81, 0x06,
        0x09, 0x38,
        0x15, 0x81,
        0x25, 0x7F,
        0x75, 0x08,
        0x95, 0x01,
        0x81, 0x06,
        0x05, 0x0C,
        0x0A, 0x38, 0x02,
        0x15, 0x81,
        0x25, 0x7F,
        0x75, 0x08,
        0x95, 0x01,
        0x81, 0x06,
        0xC0,
        0xC0,

        0x06, 0x00, 0xFF,
        0x09, 0x01,
        0xA1, 0x01,
        0x85, ControlReportId,
        0x09, 0x01,
        0x15, 0x00,
        0x26, 0xFF, 0x00,
        0x75, 0x08,
        0x95, 0x07,
        0x91, 0x02,
        0xC0,
    };

#pragma pack(push, 1)
    struct MouseReport
    {
        UCHAR ReportId;
        UCHAR Buttons;
        SHORT X;
        SHORT Y;
        CHAR Wheel;
        CHAR HorizontalWheel;
    };
#pragma pack(pop)

    static_assert(sizeof(MouseReport) == 8);

    const HID_DESCRIPTOR HidDescriptor =
    {
        sizeof(HID_DESCRIPTOR),
        HID_HID_DESCRIPTOR_TYPE,
        0x0111,
        0,
        1,
        {
            {
                HID_REPORT_DESCRIPTOR_TYPE,
                sizeof(ReportDescriptor),
            },
        },
    };

    struct DeviceContext
    {
        WDFQUEUE ManualQueue;
        HID_DEVICE_ATTRIBUTES Attributes;
        MouseReport PendingReport;
        BOOLEAN HasPendingReport;
    };

    WDF_DECLARE_CONTEXT_TYPE_WITH_NAME(DeviceContext, GetDeviceContext);

    NTSTATUS CopyToRequest(
        WDFREQUEST request,
        const void* source,
        size_t sourceSize)
    {
        WDFMEMORY memory;
        NTSTATUS status =
            WdfRequestRetrieveOutputMemory(request, &memory);
        if (!NT_SUCCESS(status))
        {
            return status;
        }

        size_t destinationSize = 0;
        WdfMemoryGetBuffer(memory, &destinationSize);
        if (destinationSize < sourceSize)
        {
            return STATUS_BUFFER_TOO_SMALL;
        }

        status = WdfMemoryCopyFromBuffer(
            memory,
            0,
            const_cast<void*>(source),
            sourceSize);
        if (NT_SUCCESS(status))
        {
            WdfRequestSetInformation(request, sourceSize);
        }
        return status;
    }

    NTSTATUS GetWritePacket(
        WDFREQUEST request,
        HID_XFER_PACKET* packet)
    {
        WDFMEMORY inputMemory;
        NTSTATUS status =
            WdfRequestRetrieveInputMemory(request, &inputMemory);
        if (!NT_SUCCESS(status))
        {
            return status;
        }

        size_t inputSize = 0;
        auto* input = static_cast<PUCHAR>(
            WdfMemoryGetBuffer(inputMemory, &inputSize));

        WDFMEMORY outputMemory;
        status = WdfRequestRetrieveOutputMemory(
            request,
            &outputMemory);
        if (!NT_SUCCESS(status))
        {
            return status;
        }

        size_t reportId = 0;
        WdfMemoryGetBuffer(outputMemory, &reportId);
        packet->reportId = static_cast<UCHAR>(reportId);
        packet->reportBuffer = input;
        packet->reportBufferLen =
            static_cast<ULONG>(inputSize);
        return STATUS_SUCCESS;
    }

    SHORT AddRelative(SHORT current, SHORT next)
    {
        LONG value = static_cast<LONG>(current) + next;
        return static_cast<SHORT>(
            value > SHRT_MAX
                ? SHRT_MAX
                : value < SHRT_MIN
                    ? SHRT_MIN
                    : value);
    }

    CHAR AddWheel(CHAR current, CHAR next)
    {
        LONG value = static_cast<LONG>(current) + next;
        return static_cast<CHAR>(
            value > CHAR_MAX
                ? CHAR_MAX
                : value < CHAR_MIN
                    ? CHAR_MIN
                    : value);
    }

    NTSTATUS SubmitMouseReport(
        DeviceContext* context,
        const MouseReport& report)
    {
        WDFREQUEST readRequest;
        NTSTATUS status = WdfIoQueueRetrieveNextRequest(
            context->ManualQueue,
            &readRequest);
        if (NT_SUCCESS(status))
        {
            status = CopyToRequest(
                readRequest,
                &report,
                sizeof(report));
            WdfRequestComplete(readRequest, status);
            return status;
        }
        if (status != STATUS_NO_MORE_ENTRIES)
        {
            return status;
        }

        if (context->HasPendingReport)
        {
            context->PendingReport.Buttons = report.Buttons;
            context->PendingReport.X = AddRelative(
                context->PendingReport.X,
                report.X);
            context->PendingReport.Y = AddRelative(
                context->PendingReport.Y,
                report.Y);
            context->PendingReport.Wheel = AddWheel(
                context->PendingReport.Wheel,
                report.Wheel);
            context->PendingReport.HorizontalWheel = AddWheel(
                context->PendingReport.HorizontalWheel,
                report.HorizontalWheel);
        }
        else
        {
            context->PendingReport = report;
            context->HasPendingReport = TRUE;
        }
        return STATUS_SUCCESS;
    }

    NTSTATUS ReadReport(
        DeviceContext* context,
        WDFREQUEST request,
        BOOLEAN* completeRequest)
    {
        if (context->HasPendingReport)
        {
            MouseReport report = context->PendingReport;
            context->PendingReport =
                MouseReport{ MouseReportId, 0, 0, 0, 0, 0 };
            context->HasPendingReport = FALSE;
            return CopyToRequest(
                request,
                &report,
                sizeof(report));
        }

        NTSTATUS status = WdfRequestForwardToIoQueue(
            request,
            context->ManualQueue);
        if (NT_SUCCESS(status))
        {
            *completeRequest = FALSE;
        }
        return status;
    }

    NTSTATUS WriteReport(
        DeviceContext* context,
        WDFREQUEST request)
    {
        HID_XFER_PACKET packet{};
        NTSTATUS status = GetWritePacket(request, &packet);
        if (!NT_SUCCESS(status))
        {
            return status;
        }
        if (packet.reportId != ControlReportId
            || packet.reportBufferLen < sizeof(MouseReport))
        {
            return STATUS_INVALID_PARAMETER;
        }

        MouseReport report{};
        CopyMemory(
            &report,
            packet.reportBuffer,
            sizeof(report));
        report.ReportId = MouseReportId;
        status = SubmitMouseReport(context, report);
        if (NT_SUCCESS(status))
        {
            WdfRequestSetInformation(
                request,
                sizeof(MouseReport));
        }
        return status;
    }

    EVT_WDF_IO_QUEUE_IO_DEVICE_CONTROL EvtIoDeviceControl;

    void EvtIoDeviceControl(
        WDFQUEUE queue,
        WDFREQUEST request,
        size_t,
        size_t,
        ULONG controlCode)
    {
        DeviceContext* context =
            GetDeviceContext(WdfIoQueueGetDevice(queue));
        NTSTATUS status = STATUS_NOT_IMPLEMENTED;
        BOOLEAN completeRequest = TRUE;

        switch (controlCode)
        {
        case IOCTL_HID_GET_DEVICE_DESCRIPTOR:
            status = CopyToRequest(
                request,
                &HidDescriptor,
                sizeof(HidDescriptor));
            break;
        case IOCTL_HID_GET_DEVICE_ATTRIBUTES:
            status = CopyToRequest(
                request,
                &context->Attributes,
                sizeof(context->Attributes));
            break;
        case IOCTL_HID_GET_REPORT_DESCRIPTOR:
            status = CopyToRequest(
                request,
                ReportDescriptor,
                sizeof(ReportDescriptor));
            break;
        case IOCTL_HID_READ_REPORT:
            status = ReadReport(
                context,
                request,
                &completeRequest);
            break;
        case IOCTL_HID_WRITE_REPORT:
        case IOCTL_UMDF_HID_SET_OUTPUT_REPORT:
            status = WriteReport(context, request);
            break;
        case IOCTL_HID_ACTIVATE_DEVICE:
        case IOCTL_HID_DEACTIVATE_DEVICE:
            status = STATUS_SUCCESS;
            break;
        default:
            break;
        }

        if (completeRequest)
        {
            WdfRequestComplete(request, status);
        }
    }

    EVT_WDF_DRIVER_DEVICE_ADD EvtDeviceAdd;

    NTSTATUS EvtDeviceAdd(
        WDFDRIVER,
        PWDFDEVICE_INIT deviceInit)
    {
        WdfFdoInitSetFilter(deviceInit);

        WDF_OBJECT_ATTRIBUTES attributes;
        WDF_OBJECT_ATTRIBUTES_INIT_CONTEXT_TYPE(
            &attributes,
            DeviceContext);

        WDFDEVICE device;
        NTSTATUS status = WdfDeviceCreate(
            &deviceInit,
            &attributes,
            &device);
        if (!NT_SUCCESS(status))
        {
            return status;
        }

        DeviceContext* context = GetDeviceContext(device);
        ZeroMemory(context, sizeof(*context));
        context->Attributes.Size =
            sizeof(context->Attributes);
        context->Attributes.VendorID = VendorId;
        context->Attributes.ProductID = ProductId;
        context->Attributes.VersionNumber = DeviceVersion;
        context->PendingReport.ReportId = MouseReportId;

        WDF_IO_QUEUE_CONFIG queueConfig;
        WDF_IO_QUEUE_CONFIG_INIT_DEFAULT_QUEUE(
            &queueConfig,
            WdfIoQueueDispatchSequential);
        queueConfig.EvtIoDeviceControl =
            EvtIoDeviceControl;
        status = WdfIoQueueCreate(
            device,
            &queueConfig,
            WDF_NO_OBJECT_ATTRIBUTES,
            WDF_NO_HANDLE);
        if (!NT_SUCCESS(status))
        {
            return status;
        }

        WDF_IO_QUEUE_CONFIG_INIT(
            &queueConfig,
            WdfIoQueueDispatchManual);
        return WdfIoQueueCreate(
            device,
            &queueConfig,
            WDF_NO_OBJECT_ATTRIBUTES,
            &context->ManualQueue);
    }
}

extern "C"
NTSTATUS DriverEntry(
    PDRIVER_OBJECT driverObject,
    PUNICODE_STRING registryPath)
{
    WDF_DRIVER_CONFIG config;
    WDF_DRIVER_CONFIG_INIT(&config, EvtDeviceAdd);
    return WdfDriverCreate(
        driverObject,
        registryPath,
        WDF_NO_OBJECT_ATTRIBUTES,
        &config,
        WDF_NO_HANDLE);
}
