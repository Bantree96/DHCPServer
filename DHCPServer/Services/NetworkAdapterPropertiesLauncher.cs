namespace DHCPServer.Services;

public static class NetworkAdapterPropertiesLauncher
{
    private const string NetworkConnectionsFolder = $"shell:::{{7007ACC7-3202-11D1-AAD2-00805FC1270E}}";

    /// <summary>
    /// 선택한 네트워크 어댑터의 Windows 속성 창을 엽니다.
    /// </summary>
    public static void Open(string adapterName)
    {
        var shellType = Type.GetTypeFromProgID($"Shell.Application")
            ?? throw new InvalidOperationException($"Windows Shell을 사용할 수 없습니다.");
        dynamic shell = Activator.CreateInstance(shellType)
            ?? throw new InvalidOperationException($"Windows Shell을 시작할 수 없습니다.");
        dynamic folder = shell.NameSpace(NetworkConnectionsFolder)
            ?? throw new InvalidOperationException($"Windows 네트워크 연결 목록을 열 수 없습니다.");
        dynamic items = folder.Items();

        for (var index = 0; index < items.Count; index++)
        {
            dynamic item = items.Item(index);
            var itemName = Convert.ToString(item.Name);
            if (!string.Equals(itemName, adapterName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            InvokePropertiesVerb(item);
            return;
        }

        throw new InvalidOperationException($"선택한 어댑터의 Windows 속성을 찾을 수 없습니다: {adapterName}");
    }

    /// <summary>
    /// Windows 표시 언어에 맞는 속성 명령을 찾아 실행합니다.
    /// </summary>
    private static void InvokePropertiesVerb(dynamic item)
    {
        dynamic verbs = item.Verbs();
        for (var index = 0; index < verbs.Count; index++)
        {
            dynamic verb = verbs.Item(index);
            var verbName = Convert.ToString(verb.Name)?.Replace($"&", string.Empty).Trim() ?? string.Empty;
            if (!verbName.Contains($"속성", StringComparison.OrdinalIgnoreCase) &&
                !verbName.Contains($"Properties", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            verb.DoIt();
            return;
        }

        throw new InvalidOperationException($"선택한 어댑터에서 Windows 속성 명령을 찾을 수 없습니다.");
    }
}
