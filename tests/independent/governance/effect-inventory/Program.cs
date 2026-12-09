using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length < 3) throw new ArgumentException("Usage: EffectInventory SOURCE_CHECKOUT OUTPUT_JSON ASSEMBLY...");
const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance|BindingFlags.DeclaredOnly;
var root=Path.GetFullPath(args[0]);
var files=args.Skip(2).Select(Path.GetFullPath).ToArray();
var search=files.Select(Path.GetDirectoryName).Distinct().ToArray();
AssemblyLoadContext.Default.Resolving += (_, reference) =>
{
    foreach(var dir in search)
    {
        var candidate=Path.Combine(dir!,reference.Name+".dll");
        if(File.Exists(candidate)) return AssemblyLoadContext.Default.LoadFromAssemblyPath(candidate);
    }
    return null;
};
var assemblies=files.Select(AssemblyLoadContext.Default.LoadFromAssemblyPath).ToArray();
var included=assemblies.ToHashSet();
var shapes=assemblies.SelectMany(a=>a.GetTypes()).ToArray();
var interfaces=new Dictionary<string,HashSet<string>>();
foreach(var t in shapes.Where(t=>!t.IsInterface && !t.IsGenericParameter))
{
    foreach(var iface in t.GetInterfaces())
    {
        var loaded=t.GetInterfaceMap(iface);
        for(var i=0;i<loaded.InterfaceMethods.Length;i++)
        {
            var target=loaded.TargetMethods[i];
            if(target==null || !included.Contains(target.Module.Assembly)) continue;
            Add(interfaces,Id(loaded.InterfaceMethods[i]),Id(target));
        }
    }
    foreach(var m in t.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.DeclaredOnly))
    {
        if (!m.IsVirtual) continue;
        var basis=m.GetBaseDefinition();
        if (m!=basis) Add(interfaces,Id(basis),Id(m));
    }
}
var opcodes=typeof(OpCodes).GetFields(BindingFlags.Static|BindingFlags.Public)
    .Select(f=>(OpCode)f.GetValue(null)!).ToDictionary(o=>unchecked((ushort)o.Value));
var bodies=new List<object>();
var issues=new List<string>();
var documents=new Dictionary<string,object>();
var identities=new List<object>();
int calls=0;
foreach(var a in assemblies)
{
    var pdbPath=Path.ChangeExtension(a.Location,".pdb");
    using var pdbFile=File.OpenRead(pdbPath);
    using var pdb=MetadataReaderProvider.FromPortablePdbStream(pdbFile);
    var symbols=pdb.GetMetadataReader();
    using var peFile=File.OpenRead(a.Location);
    using var pe=new PEReader(peFile);
    var codeView=pe.ReadDebugDirectory().Where(entry=>entry.Type==DebugDirectoryEntryType.CodeView)
        .Select(pe.ReadCodeViewDebugDirectoryData).Single();
    var pdbGuid=new Guid(symbols.DebugMetadataHeader!.Id.AsSpan().Slice(0,16));
    if(codeView.Guid!=pdbGuid) throw new InvalidDataException("PDB identity differs from " + a.GetName().Name);
    identities.Add(new {assembly=a.GetName().Name,mvid=a.ManifestModule.ModuleVersionId,dll=Sha(a.Location),pdb=Sha(pdbPath),
        entrypoint=a.EntryPoint is {} ep ? Id(ep):null});
    var names=new Dictionary<DocumentHandle,string>();
    foreach(var handle in symbols.Documents)
    {
        var d=symbols.GetDocument(handle);
        var full=symbols.GetString(d.Name).Replace('\\','/');
        var marker=new[]{"/src/","/tools/","/tests/"}.Select(value=>(value,index:full.LastIndexOf(value,StringComparison.Ordinal))).MaxBy(x=>x.index);
        var relative=marker.index<0?full[(full.LastIndexOf('/')+1)..]:full[(marker.index+1)..];
        names[handle]=relative;
        var declared=Convert.ToHexStringLower(symbols.GetBlobBytes(d.Hash));
        var path=Path.Combine(root,relative);
        var generated=relative.Contains("/obj/") || marker.index<0 || relative.EndsWith(".g.cs");
        var matched=File.Exists(path) && declared.Length==64 && declared==Sha(path);
        if(!generated && !matched) throw new InvalidDataException($"Source checksum differs or missing: {relative}");
        documents[relative]=new {path=relative,sha256=declared,generated,matched};
    }
    foreach(var t in shapes.Where(t=>t.Assembly==a))
    foreach(var m in t.GetMethods(All).Cast<MethodBase>().Concat(t.GetConstructors(All)))
    {
        var body=m.GetMethodBody();
        var id=Id(m);
        var debug=symbols.GetMethodDebugInformation(MetadataTokens.MethodDebugInformationHandle(m.MetadataToken&0xffffff));
        var points=debug.GetSequencePoints().Where(p=>!p.IsHidden).ToList();
        string? file=null;
        if(points.Count>0) names.TryGetValue(points[0].Document.IsNil?debug.Document:points[0].Document,out file);
        var kickoff=debug.GetStateMachineKickoffMethod();
        var edges=new List<object>();
        if(body?.GetILAsByteArray() is {} il) for(var ip=0;ip<il.Length;)
        {
            var offset=ip;
            var first=il[ip++];
            var op=opcodes[first==0xfe?(ushort)(0xfe00|il[ip++]):first];
            var size=op.OperandType switch
            {
                OperandType.InlineNone=>0, OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar=>1,
                OperandType.InlineVar=>2, OperandType.InlineI8 or OperandType.InlineR=>8,
                OperandType.InlineSwitch=>4+4*BitConverter.ToInt32(il,ip), _=>4
            };
            if(op.OperandType==OperandType.InlineMethod)
            {
                var token=BitConverter.ToInt32(il,ip);
                MethodBase? callee;
                try {callee=m.Module.ResolveMethod(token,t.IsGenericType?t.GetGenericArguments():null,m.IsGenericMethod?m.GetGenericArguments():null);}
                catch(Exception e) when(e is TypeLoadException or BadImageFormatException or ArgumentException or FileNotFoundException)
                {issues.Add($"{id}@{offset}: {e.GetType().Name}");callee=null;}
                if(callee!=null)
                {
                    var ty=callee.DeclaringType;
                    var sourceLine=points.LastOrDefault(p=>p.Offset<=offset).StartLine;
                    edges.Add(new {op=op.Name,il=offset,line=sourceLine,target=Id(callee),api=Label(callee),
                        kind=ty!=null && typeof(Delegate).IsAssignableFrom(ty) && callee.Name=="Invoke" ? "delegate-invocation" :
                            op==OpCodes.Ldftn || op==OpCodes.Ldvirtftn ? "delegate-binding" :
                            ty?.IsInterface==true?"interface-dispatch":callee.IsVirtual && op==OpCodes.Callvirt?"virtual-dispatch":"direct"});
                    calls++;
                }
            }
            if(op==OpCodes.Calli) issues.Add($"{id}@{offset}: indirect function pointer");
            ip+=size;
        }
        var imported=(m.Attributes&MethodAttributes.PinvokeImpl)!=0;
        bodies.Add(new {id,name=Label(m),file,line=points.FirstOrDefault().StartLine,nativeImport=imported,
            asyncKickoff=kickoff.IsNil?null:$"{a.GetName().Name}:{MetadataTokens.GetToken(kickoff):x8}",edges});
    }
}
using var output=File.Create(args[1]);
JsonSerializer.Serialize(output,new {version=1,assemblies=identities,documents=documents.Values,methods=bodies,dispatchCandidates=interfaces,
    unresolved=issues,methodCount=bodies.Count,callSites=calls});
Console.WriteLine($"{assemblies.Length} assemblies, {bodies.Count} compiled methods, {calls} typed IL call sites, {issues.Count} unresolved IL call sites.");
return;

static string Id(MethodBase m)=>$"{m.Module.Assembly.GetName().Name}:{m.MetadataToken:x8}";
static string Label(MethodBase m)
{
    var type=m.DeclaringType;
    return (type?.IsGenericType==true?type.GetGenericTypeDefinition().FullName:type?.FullName)+"::"+m.Name;
}
static string Sha(string file)
{
    using var stream=File.OpenRead(file);
    return Convert.ToHexStringLower(SHA256.HashData(stream));
}
static void Add(Dictionary<string,HashSet<string>> table,string origin,string candidate)
{
    if(!table.TryGetValue(origin,out var values)) table[origin]=values=[];
    values.Add(candidate);
}
