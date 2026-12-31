using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace DarkwoodMultiplayerFramework.DarkwoodAdapter;

public static class DarkwoodSaveBundle
{
    private const int Magic=0x44534650,Schema=3,MaxFiles=24; private const long MaxBytes=128L*1024*1024;
    private static readonly string[] Files={"sav.dat","sav.dat_bak","savs.dat","savs.dat_bak","savch.dat","savch.dat_bak"};
    /// <summary>客户端专用打包：剥离 savs.dat 中的 A* 导航图（实测约占总文件 63%），
    /// 客户端是视觉镜像（怪物 AI 冻结、无本地寻路），大幅缩短弱机加载时间。</summary>
    public static byte[] BuildForClient(string baseDirectory,int profileId)=>BuildInternal(baseDirectory,profileId,StripGraphs);
    public static byte[] Build(string baseDirectory,int profileId)=>BuildInternal(baseDirectory,profileId,null);
    private static byte[] BuildInternal(string baseDirectory,int profileId,System.Func<string,byte[],byte[]>? transform)
    {
        ValidateProfile(profileId);var list=new List<KeyValuePair<string,byte[]>>();Add(list,baseDirectory,"profs.dat",true,transform);Add(list,baseDirectory,"profs.dat_bak",false,transform);Add(list,baseDirectory,"playerState.dat",false,transform);var profile=Path.Combine(baseDirectory,"prof"+profileId);foreach(var f in Files)Add(list,profile,Path.Combine("prof"+profileId,f),false,transform,f);
        if(!list.Any(x=>x.Key.EndsWith("sav.dat",StringComparison.OrdinalIgnoreCase))||!list.Any(x=>x.Key.EndsWith("savs.dat",StringComparison.OrdinalIgnoreCase)))throw new FileNotFoundException("Active profile save files are missing.");
        using var output=new MemoryStream();using(var gzip=new GZipStream(output,CompressionLevel.Optimal,true))using(var writer=new BinaryWriter(gzip,Encoding.UTF8,true)){writer.Write(Magic);writer.Write(Schema);writer.Write(profileId);writer.Write(list.Count);foreach(var file in list){writer.Write(file.Key.Replace('\\','/'));writer.Write(file.Value.Length);writer.Write(file.Value);}}return output.ToArray();
    }
    // Only the network copy may be changed. A -1 location ID is a placeholder,
    // not a loaded room. Let vanilla rebuild it before the registry scan.
    private static byte[] RestoreGuestRoom(byte[] data, string room)
    {
        bool story = DarkwoodMultiplayerFramework.Core.InstanceEntry.StoryStart(room).Length > 0;
        if (!story && room != "dream_tutorial_00" && room != "dream_tutorial_01") return data;
        using var reader = new Newtonsoft.Json.JsonTextReader(new StringReader(Encoding.UTF8.GetString(data).TrimStart('\uFEFF')));
        reader.DateParseHandling = Newtonsoft.Json.DateParseHandling.None;
        var save = Newtonsoft.Json.Linq.JObject.Load(reader);
        var dream = save["drS"];
        var outside = save["outS"];
        if (dream == null || outside == null || (bool?)dream["wantToDream"] != false ||
            (string?)outside["currentLocationName"] != room ||
            !(outside["spawnedLocationsKeys"] is Newtonsoft.Json.Linq.JArray keys) ||
            !(outside["spawnedLocationsValuesIDs"] is Newtonsoft.Json.Linq.JArray ids) ||
            keys.Count != ids.Count || !((int?)outside["actualSpawnedLocationsCount"] is int count) ||
            count < keys.Count || (!story && count != keys.Count)) return data;
        var index = keys.ToList().FindIndex(k => (string?)k == room);
        if (index < 0 || (int?)ids[index] != -1) return data;
        // Vanilla writes zero for children of an unsaved transform, but the
        // loader expects -1 for no serialized parent. Only touch the guest copy.
        if (story && save["savedObjs"] is Newtonsoft.Json.Linq.JArray objects &&
            !objects.Any(obj => (int?)obj["ID"] == 0))
        {
            int fixedParents = 0;
            foreach (var obj in objects)
            {
                if ((int?)obj["pID"] != 0) continue;
                obj["pID"] = -1;
                fixedParents++;
            }
            UnityEngine.Debug.Log($"[JOIN] normalized unsaved parents={fixedParents}");
        }
        keys.RemoveAt(index);
        ids.RemoveAt(index);
        // Discard only the unserializable placeholder. Destroyed rooms still
        // contribute to the counter. Preserve the borrowed slot at exhaustion.
        var cursor = count - 1;
        if (story)
        {
            var location = Singleton<Dreams>.Instance.dreamLocation;
            var anchors = HarmonyLib.AccessTools.Field(typeof(OutsideLocations), "locationPositions")
                ?.GetValue(Singleton<OutsideLocations>.Instance) as List<UnityEngine.Vector3>;
            if (anchors != null && count >= anchors.Count && location != null && location.playerSpawn != null)
            {
                var pos = location.playerSpawn.transform.position;
                if (cursor >= anchors.Count || UnityEngine.Mathf.Abs(pos.x - anchors[cursor].x) >= 12500f ||
                    UnityEngine.Mathf.Abs(pos.z - anchors[cursor].z) >= 12500f) cursor = count;
            }
        }
        outside["actualSpawnedLocationsCount"] = cursor;
        outside["currentLocationName"] = "";
        dream["wantToDream"] = true;
        dream["dreamName"] = room;
        UnityEngine.Debug.Log("[JOIN] Restoring guest room " + room);
        return Encoding.UTF8.GetBytes(save.ToString(Newtonsoft.Json.Formatting.None));
    }

    private static byte[] StripGraphs(string relative,byte[] data)
    {
        var normalized=relative.Replace('/','\\');
        var name=Path.GetFileName(normalized);
        if (name.Equals("sav.dat", StringComparison.OrdinalIgnoreCase))
        {
            var dreams = Singleton<Dreams>.Instance;
            if (dreams != null && dreams.dreaming && dreams.preset != null &&
                !dreams.switchingDream && !dreams.wantToDream)
                return RestoreGuestRoom(data, dreams.preset.name);
        }
        if(!name.Equals("savs.dat",StringComparison.OrdinalIgnoreCase)&&!name.Equals("savs.dat_bak",StringComparison.OrdinalIgnoreCase))return data;
        var text=Encoding.UTF8.GetString(data);
        // 保护：graph 字段缺失或出现次数不是 1（未来存档 schema 变化）→ 原样传输，
        // 客户端侧的图反序列化跳过补丁仍会兜底，功能不受影响。
        var stripped=DarkwoodMultiplayerFramework.Core.DarkwoodSaveStrip.TryStrip(text);
        if(stripped==null)return data;
        try
        {
            // 保护：剥离后立即做 JSON 结构验证（运行时验证，不只在开发机测试时验证）。
            var parsed=Newtonsoft.Json.Linq.JObject.Parse(stripped);
            if(parsed["graph"]==null)throw new System.IO.InvalidDataException("graph field missing after strip.");
            UnityEngine.Debug.Log("DMF 客户端存档打包：已剥离 A* 导航图（"+text.Length+" → "+stripped.Length+" 字符，约 -"+100L*(text.Length-stripped.Length)/Math.Max(1,text.Length)+"%）。");
            return Encoding.UTF8.GetBytes(stripped);
        }
        catch
        {
            UnityEngine.Debug.LogWarning("DMF 客户端存档打包：剥离后 JSON 验证失败，回退为原样传输完整存档。");
            return data;
        }
    }
    public static int Extract(byte[] bundle,string destination)
    {
        Directory.CreateDirectory(destination);using var input=new MemoryStream(bundle,false);using var gzip=new GZipStream(input,CompressionMode.Decompress);using var reader=new BinaryReader(gzip,Encoding.UTF8);if(reader.ReadInt32()!=Magic||reader.ReadInt32()!=Schema)throw new InvalidDataException("Save bundle header mismatch.");var profile=reader.ReadInt32();var count=reader.ReadInt32();ValidateProfile(profile);if(count<=0||count>MaxFiles)throw new InvalidDataException("Save bundle file count is invalid.");var root=Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;long total=0;for(var i=0;i<count;i++){var relative=reader.ReadString().Replace('/',Path.DirectorySeparatorChar);if(!Allowed(relative,profile))throw new InvalidDataException("Rejected save path: "+relative);var length=reader.ReadInt32();total+=length;if(length<0||total>MaxBytes)throw new InvalidDataException("Extracted save size is invalid.");var data=reader.ReadBytes(length);if(data.Length!=length)throw new EndOfStreamException(relative);var path=Path.GetFullPath(Path.Combine(root,relative));if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Save path escaped destination.");var parent=Path.GetDirectoryName(path);if(parent==null)throw new InvalidDataException("Save path has no parent.");Directory.CreateDirectory(parent);File.WriteAllBytes(path,data);}return profile;
    }
    private static void Add(List<KeyValuePair<string,byte[]>> list,string directory,string relative,bool required,System.Func<string,byte[],byte[]>? transform,string? fileName=null){var path=Path.Combine(directory,fileName??relative);if(!File.Exists(path)){if(required)throw new FileNotFoundException("Required save file missing.",path);return;}using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);if(stream.Length<0||stream.Length>MaxBytes)throw new InvalidDataException("Save file too large.");var data=new byte[stream.Length];var offset=0;while(offset<data.Length){var read=stream.Read(data,offset,data.Length-offset);if(read<=0)throw new EndOfStreamException(path);offset+=read;}if(transform!=null)data=transform(relative,data);list.Add(new KeyValuePair<string,byte[]>(relative,data));}
    private static bool Allowed(string path,int profile){if(path.Equals("profs.dat",StringComparison.OrdinalIgnoreCase)||path.Equals("profs.dat_bak",StringComparison.OrdinalIgnoreCase)||path.Equals("playerState.dat",StringComparison.OrdinalIgnoreCase))return true;var prefix="prof"+profile+Path.DirectorySeparatorChar;if(!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))return false;var name=path.Substring(prefix.Length);return Files.Any(x=>x.Equals(name,StringComparison.OrdinalIgnoreCase));}
    private static void ValidateProfile(int id){if(id<1||id>5)throw new InvalidDataException("Invalid profile id.");}
}
