from pathlib import Path
import uuid, hashlib, xml.etree.ElementTree as ET
folder=Path(__file__).resolve().parent
payload=folder/'installed'
def ident(kind,p):
    return kind+hashlib.sha256(str(p).lower().encode()).hexdigest()[:24]
def guid(s):
    return str(uuid.uuid5(uuid.UUID("6998ad83-07b6-46b2-b500-bcb29fbda390"),s.lower())).upper()
xml=r"""<Wix xmlns="http://schemas.microsoft.com/wix/2006/wi">
<Product Id="C6917F34-1666-4310-9447-4566787F7C73" Name="BiliVision HDR Analyzer" Language="2052" Codepage="936" Version="1.0.0" Manufacturer="BiliVision" UpgradeCode="6998AD83-07B6-46B2-B500-BCB29FBDA390">
<Package InstallerVersion="500" InstallScope="perUser" InstallPrivileges="limited" Compressed="yes" Platform="x64" SummaryCodepage="936" Description="BiliVision HDR Analyzer 1.0.0 x64"/>
<MajorUpgrade DowngradeErrorMessage="已安装更新版本的 BiliVision HDR Analyzer。" Schedule="afterInstallInitialize"/>
<MediaTemplate EmbedCab="yes" CompressionLevel="mszip" />
<Property Id="BVBUILD" Secure="yes"><RegistrySearch Id="ReadWindowsBuild" Root="HKLM" Key="SOFTWARE\Microsoft\Windows NT\CurrentVersion" Name="CurrentBuildNumber" Type="raw" Win64="yes"/></Property>
<Condition Message="请在 64 位 Windows 10 2004 或更新系统上安装。">Installed OR (VersionNT64 AND BVBUILD &gt;= "19041")</Condition>
<Icon Id="BiliVision.ico" SourceFile="installed\Assets\BiliVision.ico"/>
<Property Id="ARPPRODUCTICON" Value="BiliVision.ico"/>
<Property Id="WIXUI_INSTALLDIR" Value="INSTALLFOLDER"/>
<UIRef Id="WixUI_InstallDir"/>
<UI>
<Publish Dialog="WelcomeDlg" Control="Next" Event="NewDialog" Value="InstallDirDlg" Order="5">NOT Installed</Publish>
<Publish Dialog="InstallDirDlg" Control="Back" Event="NewDialog" Value="WelcomeDlg" Order="5">1</Publish>
</UI>
<Directory Id="TARGETDIR" Name="SourceDir">
  <Directory Id="LocalAppDataFolder">

      <Directory Id="INSTALLFOLDER" Name="BiliVision HDR Analyzer"/>
  </Directory>
  <Directory Id="ProgramMenuFolder">
    <Component Id="StartMenuEntry" Guid="F340F8E0-40D7-43B5-BDF3-54D73E5D8BFB" Win64="yes">
      <Shortcut Id="MenuLink" Name="BiliVision HDR Analyzer" Target="[INSTALLFOLDER]BiliVision.HDRAnalyzer.exe" WorkingDirectory="INSTALLFOLDER" Icon="BiliVision.ico" Description="BiliVision HDR Analyzer"/>
      <RegistryValue Root="HKCU" Key="Software\BiliVision\HDRAnalyzer\Setup" Name="Menu" Type="integer" Value="1" KeyPath="yes"/>
    </Component>
  </Directory>
</Directory>
<Feature Id="Main" Title="BiliVision HDR Analyzer" Level="1" Display="hidden" Absent="disallow">
<ComponentRef Id="StartMenuEntry"/>
</Feature>
</Product>
</Wix>"""
ns='http://schemas.microsoft.com/wix/2006/wi'
ET.register_namespace('',ns)
root=ET.fromstring(xml)
def tag(t):return '{'+ns+'}'+t
def child(p,t,**a):return ET.SubElement(p,tag(t),a)
feature=root.find('.//'+tag('Feature'))
target=root.find(".//"+tag('Directory')+"[@Id='INSTALLFOLDER']")
def populate(d,elem):
    name=str(d.relative_to(payload))
    c=ident('C',name)
    # HKCU key paths make every per-user directory independently repairable.
    comp=child(elem,'Component',Id=c,Guid=guid(name),Win64='yes')
    child(comp,'RegistryValue',Root='HKCU',Key=r'Software\BiliVision\HDRAnalyzer\Setup',Name=c,Type='integer',Value='1',KeyPath='yes')
    child(comp,'RemoveFolder',Id=ident('R',name),On='uninstall')
    child(feature,'ComponentRef',Id=c)
    for item in sorted(d.iterdir()):
        path=item.relative_to(payload)
        if item.is_dir():
            populate(item,child(elem,'Directory',Id=ident('D',path),Name=item.name))
        else:
            fid='MainExe' if str(path)=='BiliVision.HDRAnalyzer.exe' else ident('F',path)
            child(comp,'File',Id=fid,Name=item.name,Source=str(item.relative_to(folder)),KeyPath='no',Checksum='yes')
populate(payload,target)
ET.indent(root)
ET.ElementTree(root).write(folder/'setup.wxs',encoding='utf-8',xml_declaration=True)

