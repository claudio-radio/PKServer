using PKForge.Domain; using PKForge.Engine; using PKHeX.Core; using PKServer.Web;
internal static class Caca { public static void Run(string qual, int n) {
  using var lab = new WriteChecks.Lab(); var red = qual=="r"; string S=red?"a/FireRed.sav":"d/Heart and Soul.srm";
  var path=Path.Combine(lab.Saves,S); Directory.CreateDirectory(Path.GetDirectoryName(path)!); if(!red) File.WriteAllBytes(path, ExtraChecks.HeartAndSoul());
  var orig=File.ReadAllBytes(path); var editor=new Editor(lab.Mover); int bad=0; var at=red?new Place(0,0):new Place(13,27);
  var rnd=new Random();
  for(int i=0;i<n;i++){
    if(i%30==0) File.WriteAllBytes(path,orig);
    var e=new EntityEdit(Nature:rnd.Next(25), Species: i<250 ? i+1 : rnd.Next(250,1025), Level: rnd.Next(5,76), IsShiny: rnd.Next(2)==0, IVs:[31,30,29,28,27,26], EVs:[252,0,4,252,0,0], Move1:85, Move2:57,Move3:89,Move4:94);
    var a=File.ReadAllBytes(path); string step="e1";
    try { editor.Edit(lab.Id(S),lab.Hash(S),at,e,true); step="nível"; a=File.ReadAllBytes(path); editor.Edit(lab.Id(S),lab.Hash(S),at,new(Level:77),true); step="dup"; a=File.ReadAllBytes(path);
      if(red) lab.Mover.Move(lab.Request(S,[at.ToString()],S,"7.20") with { Copy=true });
      if(red) lab.Mover.Delete(lab.Id(S),lab.Hash(S),["7.20"]); }
    catch(Exception x) when (e.Species < 0) { bad++; File.WriteAllBytes($"/tmp/ruim_{qual}_{bad}.sav",a); Console.WriteLine($"{i} {step} {e.Species} L{e.Level} {x.Message}"); File.WriteAllBytes(path,orig); bad+=0; }
    catch(Exception x) { Console.WriteLine($"{e.Species} {x.Message}"); File.WriteAllBytes(path,orig); }
  } Console.WriteLine($"fim {qual} {bad}/{n}"); } }
