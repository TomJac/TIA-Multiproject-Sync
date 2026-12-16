import json, os, sys
root = sys.argv[1]

def tag(name, dt, addr, comment, id0):
    c = f"""
        <ObjectList>
          <MultilingualText ID="{id0+1}" CompositionName="Comment">
            <ObjectList>
              <MultilingualTextItem ID="{id0+2}" CompositionName="Items">
                <AttributeList>
                  <Culture>de-DE</Culture>
                  <Text>{comment}</Text>
                </AttributeList>
              </MultilingualTextItem>
            </ObjectList>
          </MultilingualText>
        </ObjectList>""" if comment else ""
    return f"""
      <SW.Tags.PlcTag ID="{id0}" CompositionName="Tags">
        <AttributeList>
          <DataTypeName>{dt}</DataTypeName>
          <ExternalAccessible>true</ExternalAccessible>
          <ExternalVisible>true</ExternalVisible>
          <ExternalWritable>true</ExternalWritable>
          <LogicalAddress>{addr}</LogicalAddress>
          <Name>{name}</Name>
        </AttributeList>{c}
      </SW.Tags.PlcTag>"""

def tagtable(name, tags):
    body = "".join(tag(*t, id0=10*(i+1)) for i, t in enumerate(tags))
    return f"""<?xml version="1.0" encoding="utf-8"?>
<!-- Synthetisches Beispiel, nachgebildet; wird durch echte Exporte ersetzt. -->
<Document>
  <Engineering version="V20" />
  <SW.Tags.PlcTagTable ID="0">
    <AttributeList>
      <Name>{name}</Name>
    </AttributeList>
    <ObjectList>{body}
    </ObjectList>
  </SW.Tags.PlcTagTable>
</Document>
"""

FB_MOTOR = """FUNCTION_BLOCK "FB_Motor"
{ S7_Optimized_Access := 'TRUE' }
VERSION : 0.1
   VAR_INPUT 
      start : Bool;   // Startbefehl
      stop : Bool;   // Stoppbefehl
   END_VAR

   VAR_OUTPUT 
      run : Bool;   // Motor laeuft
   END_VAR


BEGIN
	// Selbsthaltung
	#run := (#start OR #run) AND NOT #stop;
END_FUNCTION_BLOCK

"""
FC_LOGIC = """FUNCTION "FC_Logic" : Void
{ S7_Optimized_Access := 'TRUE' }
VERSION : 0.1
   VAR_INPUT 
      level : Int;
   END_VAR

   VAR_OUTPUT 
      alarm : Bool;
   END_VAR


BEGIN
	#alarm := #level > {LIMIT};
END_FUNCTION

"""
DB_PARA = """DATA_BLOCK "DB_Parameter"
{ S7_Optimized_Access := 'TRUE' }
VERSION : 0.1
NON_RETAIN
   VAR 
      speed : Int := {SPEED};   // Sollwert Drehzahl
      ramp : Time := T#2S;
   END_VAR


BEGIN

END_DATA_BLOCK

"""
UDT_MOTOR = """TYPE "UDT_Motor"
VERSION : 0.1
   STRUCT
      running : Bool;
      current : Real;
   END_STRUCT;

END_TYPE

"""
FC_SIMPLE = """FUNCTION "{NAME}" : Void
{ S7_Optimized_Access := 'TRUE' }
VERSION : 0.1
BEGIN
	;
END_FUNCTION

"""

def obj(kind, name, typ, number, lang, src=None, xml=None, group=""):
    return {"Kind": kind, "Name": name, "GroupPath": group, "TypeName": typ, "Number": number,
            "Language": lang, "IsConsistent": True, "IsKnowHowProtected": False,
            "SourceFile": src, "XmlFile": xml, "ExportMs": 0}

def project(name, files, objects, plc="PLC_1"):
    d = os.path.join(root, name)
    for rel, text in files.items():
        p = os.path.join(d, plc, rel)
        os.makedirs(os.path.dirname(p), exist_ok=True)
        open(p, "w", encoding="utf-8").write(text)
    man = {"FormatVersion": 1, "ProjectPath": f"C:\\\\TIA\\\\{name}.ap20", "ProjectName": name, "TiaVersion": "V20",
           "ExporterVersion": "beispiel", "ExportedAtUtc": "2026-12-16T00:00:00Z",
           "Plcs": [{"Name": plc, "Folder": plc, "Objects": objects}],
           "Timings": {"OpenMs": 0, "CompileMs": 0, "ExportMs": 0, "TotalMs": 0}}
    open(os.path.join(d, "manifest.json"), "w", encoding="utf-8").write(json.dumps(man, indent=2))

base_objs = lambda extra: [
    obj("Block", "FB_Motor", "FB", 1, "SCL", "Blocks/Antriebe/FB_Motor.scl", group="Antriebe"),
    obj("Block", "FC_Logic", "FC", 1, "SCL", "Blocks/FC_Logic.scl"),
    obj("DataBlock", "DB_Parameter", "GlobalDB", 10, "DB", "Blocks/DB_Parameter.db"),
    obj("Udt", "UDT_Motor", "UDT", None, None, "Types/UDT_Motor.udt"),
    obj("TagTable", "Motoren", "TagTable", None, None, xml="Tags/Motoren.xml"),
] + extra

# Master
project("Master", {
    "Blocks/Antriebe/FB_Motor.scl": FB_MOTOR,
    "Blocks/FC_Logic.scl": FC_LOGIC.replace("{LIMIT}", "100"),
    "Blocks/DB_Parameter.db": DB_PARA.replace("{SPEED}", "1500"),
    "Types/UDT_Motor.udt": UDT_MOTOR,
    "Blocks/FC_Neu.scl": FC_SIMPLE.replace("{NAME}", "FC_Neu"),
    "Tags/Motoren.xml": tagtable("Motoren", [("M1_Start", "Bool", "%I0.0", "Start Motor 1"),
                                             ("M1_Stop", "Bool", "%I0.1", "Stopp Motor 1"),
                                             ("M1_Run", "Bool", "%Q0.0", "Motor 1 laeuft")]),
}, base_objs([obj("Block", "FC_Neu", "FC", 2, "SCL", "Blocks/FC_Neu.scl")]))

# Anlage 1: Kommentar in FB, Startwert im DB, Code im FC, andere Adressen, FC_Neu fehlt, FC_Lokal extra
project("Anlage_01", {
    "Blocks/Antriebe/FB_Motor.scl": FB_MOTOR.replace("// Selbsthaltung", "// Selbsthaltung mit Stopp-Vorrang").replace("\t#run", "    #run"),
    "Blocks/FC_Logic.scl": FC_LOGIC.replace("{LIMIT}", "90"),
    "Blocks/DB_Parameter.db": DB_PARA.replace("{SPEED}", "1450"),
    "Types/UDT_Motor.udt": UDT_MOTOR,
    "Blocks/FC_Lokal.scl": FC_SIMPLE.replace("{NAME}", "FC_Lokal"),
    "Tags/Motoren.xml": tagtable("Motoren", [("M1_Start", "Bool", "%I4.0", "Start Motor 1"),
                                             ("M1_Stop", "Bool", "%I4.1", "Stopp Motor 1"),
                                             ("M1_Run", "Bool", "%Q4.0", "Motor 1 laeuft")]),
}, base_objs([obj("Block", "FC_Lokal", "FC", 3, "SCL", "Blocks/FC_Lokal.scl")]), plc="Anlage01_CPU")

# Anlage 2: identisch bis auf Adressen und eine fehlende Variable
project("Anlage_02", {
    "Blocks/Antriebe/FB_Motor.scl": FB_MOTOR,
    "Blocks/FC_Logic.scl": FC_LOGIC.replace("{LIMIT}", "100"),
    "Blocks/DB_Parameter.db": DB_PARA.replace("{SPEED}", "1500"),
    "Types/UDT_Motor.udt": UDT_MOTOR,
    "Blocks/FC_Neu.scl": FC_SIMPLE.replace("{NAME}", "FC_Neu"),
    "Tags/Motoren.xml": tagtable("Motoren", [("M1_Start", "Bool", "%I8.0", "Start Motor 1"),
                                             ("M1_Run", "Int", "%QW8", "Motor 1 laeuft")]),
}, base_objs([obj("Block", "FC_Neu", "FC", 2, "SCL", "Blocks/FC_Neu.scl")]), plc="Anlage02_CPU")
