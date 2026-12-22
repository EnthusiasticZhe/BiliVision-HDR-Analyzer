$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$inst=New-Object -ComObject WindowsInstaller.Installer
$db=$inst.OpenDatabase((Join-Path $PWD 'Setup.msi'),1)
$selection=$db.OpenView('SELECT * FROM `File`')
$selection.Execute()
$ids=@('Fc60d09577fd5f55e1e55dfb9','Fc104a8cbe0118ed04391d96f','Ff218415b4fe94603acb3a9d3','F93fa4d3918e9894377430e98','F88eee8f28ea7ac266255111e','F1dc483124c37819a8537a0d5','F3bb7f795433a6f85072064fc','F74ac977ef38584a8ebce9f59')
$n=0
while ($r=$selection.Fetch()){
 if($ids -contains $r.StringData(1)){
  if($r.StringData(3) -notlike '*xaml*'){throw 'Unexpected resource'}
  "$($r.StringData(3)) neutral in MSI File table"
  $r.StringData(6)='0'
  $selection.Modify(2,$r)
  $n++
 }
}
$selection.Close()
if($n -ne 8){throw 'expected 8 WinUI resource entries'}
$db.Commit()
