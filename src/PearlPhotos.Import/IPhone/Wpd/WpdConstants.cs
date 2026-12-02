using System.Runtime.InteropServices;

namespace PearlPhotos.Import;

internal static class WpdConstants
{
    public const string DeviceObjectId = "DEVICE";
    public const uint StgmRead = 0x00000000;

    public static readonly Guid ContentTypeFolder = new("27E2E392-A111-48E0-AB0C-E17705A05F85");
    public static readonly Guid ContentTypeFunctionalObject = new("99ED0160-17FF-4C44-9D98-1D7A6F941921");
    public static readonly Guid ContentTypeImage = new("ef2107d5-a52a-4243-a26b-62d4176d7603");
    public static readonly Guid ContentTypeVideo = new("9261b03c-3d78-4519-85e3-02c5e1f50bb9");

    private static readonly Guid ObjectPropertySet = new("EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C");
    private static readonly Guid ResourcePropertySet = new("E81E79BE-34F0-41BF-B53F-F1A06AE87842");

    public static readonly WpdPropertyKey ObjectId = new(ObjectPropertySet, 2);
    public static readonly WpdPropertyKey ObjectParentId = new(ObjectPropertySet, 3);
    public static readonly WpdPropertyKey ObjectName = new(ObjectPropertySet, 4);
    public static readonly WpdPropertyKey ObjectPersistentUniqueId = new(ObjectPropertySet, 5);
    public static readonly WpdPropertyKey ObjectFormat = new(ObjectPropertySet, 6);
    public static readonly WpdPropertyKey ObjectContentType = new(ObjectPropertySet, 7);
    public static readonly WpdPropertyKey ObjectSize = new(ObjectPropertySet, 11);
    public static readonly WpdPropertyKey ObjectOriginalFileName = new(ObjectPropertySet, 12);
    public static readonly WpdPropertyKey ObjectDateCreated = new(ObjectPropertySet, 18);
    public static readonly WpdPropertyKey ObjectDateModified = new(ObjectPropertySet, 19);
    public static readonly WpdPropertyKey ObjectDateAuthored = new(ObjectPropertySet, 20);

    private static readonly Guid MediaPropertySet = new("2ED8BA05-0AD3-42DC-B0D0-BC95AC396AC8");

    public static readonly WpdPropertyKey MediaDuration = new(MediaPropertySet, 19);
    public static readonly WpdPropertyKey MediaWidth = new(MediaPropertySet, 22);
    public static readonly WpdPropertyKey MediaHeight = new(MediaPropertySet, 23);

    /// <summary>Names of the object and media properties Pearl knows, for diagnostics.</summary>
    public static string Describe(Guid formatId, uint propertyId)
        => formatId == ObjectPropertySet
            ? propertyId switch
            {
                2 => "WPD_OBJECT_ID",
                3 => "WPD_OBJECT_PARENT_ID",
                4 => "WPD_OBJECT_NAME",
                5 => "WPD_OBJECT_PERSISTENT_UNIQUE_ID",
                6 => "WPD_OBJECT_FORMAT",
                7 => "WPD_OBJECT_CONTENT_TYPE",
                9 => "WPD_OBJECT_ISHIDDEN",
                10 => "WPD_OBJECT_ISSYSTEM",
                11 => "WPD_OBJECT_SIZE",
                12 => "WPD_OBJECT_ORIGINAL_FILE_NAME",
                13 => "WPD_OBJECT_NON_CONSUMABLE",
                18 => "WPD_OBJECT_DATE_CREATED",
                19 => "WPD_OBJECT_DATE_MODIFIED",
                20 => "WPD_OBJECT_DATE_AUTHORED",
                26 => "WPD_OBJECT_CAN_DELETE",
                _ => $"WPD_OBJECT_{propertyId}"
            }
            : formatId == MediaPropertySet
                ? propertyId switch
                {
                    19 => "WPD_MEDIA_DURATION",
                    22 => "WPD_MEDIA_WIDTH",
                    23 => "WPD_MEDIA_HEIGHT",
                    _ => $"WPD_MEDIA_{propertyId}"
                }
                : formatId == ResourcePropertySet ? $"WPD_RESOURCE_{propertyId}" : $"{formatId}/{propertyId}";

    public static readonly WpdPropertyKey ResourceDefault = new(ResourcePropertySet, 0);

    // Client information (PortableDevice.h, WPD_CLIENT_INFORMATION_PROPERTIES_V1): who opens a device and how (T64).
    private static readonly Guid ClientInformationSet = new("204D9F0C-2292-4080-9F42-40664E70F859");
    public static readonly WpdPropertyKey ClientName = new(ClientInformationSet, 2);
    public static readonly WpdPropertyKey ClientMajorVersion = new(ClientInformationSet, 3);
    public static readonly WpdPropertyKey ClientMinorVersion = new(ClientInformationSet, 4);
    public static readonly WpdPropertyKey ClientRevision = new(ClientInformationSet, 5);
    public static readonly WpdPropertyKey ClientSecurityQualityOfService = new(ClientInformationSet, 8);
    public static readonly WpdPropertyKey ClientDesiredAccess = new(ClientInformationSet, 9);
    public static readonly WpdPropertyKey ClientShareMode = new(ClientInformationSet, 10);

    public const uint GenericRead = 0x80000000;
    public const uint GenericWrite = 0x40000000;
    public const uint GenericAll = 0x10000000;
    public const uint FileShareRead = 0x1;
    public const uint FileShareWrite = 0x2;
    public const uint SecurityImpersonation = 0x00020000;

    /// <summary>WPD_RESOURCE_THUMBNAIL: the small picture the device keeps for an object (usually a JPEG).</summary>
    public static readonly WpdPropertyKey ResourceThumbnail = new(new Guid("C7C407BA-98FA-46B5-9960-23FEC124CFDE"), 0);
}

[StructLayout(LayoutKind.Sequential)]
internal readonly struct WpdPropertyKey
{
    public WpdPropertyKey(Guid fmtid, uint pid)
    {
        FormatId = fmtid;
        PropertyId = pid;
    }

    public readonly Guid FormatId;
    public readonly uint PropertyId;
}
