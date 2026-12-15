namespace DeskBridge;

internal enum FileDevice {Surface=1,Mac=2,Android=3}

// Only fingerprints of DB1 material proven by the authenticated connection.
// No addresses, display names, session credentials or new secrets are stored.
internal sealed record FileApprovals(string Surface="",string Mac="",string Android=""){
    internal string Get(FileDevice d)=>(d switch{FileDevice.Surface=>Surface,FileDevice.Mac=>Mac,FileDevice.Android=>Android,_=>null})??"";
    internal FileApprovals With(FileDevice d,string id)=>d switch{
        FileDevice.Surface=>this with{Surface=id},FileDevice.Mac=>this with{Mac=id},FileDevice.Android=>this with{Android=id},_=>throw new ArgumentOutOfRangeException(nameof(d))};
}
