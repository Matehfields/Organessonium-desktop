# Imported by Create-Msi.ps1 alongside the core Windows Installer tables.
$dialogTables = @('TextStyle', 'Dialog', 'Control', 'CheckBox', 'ControlEvent', 'EventMapping', 'InstallUISequence')

Write-Idt -Name 'TextStyle' -Columns @('TextStyle', 'FaceName', 'Size', 'Color', 'StyleBits') -Types @('s72', 'l32', 'i2', 'I4', 'I2') -PrimaryKeys @('TextStyle') -Directory $idtDirectory -Rows @(
    @('InstallerFont', 'Segoe UI', '9', '', '')
)

Write-Idt -Name 'Dialog' -Columns @('Dialog', 'HCentering', 'VCentering', 'Width', 'Height', 'Attributes', 'Title', 'Control_First', 'Control_Default', 'Control_Cancel') -Types @('s72', 'i2', 'i2', 'i2', 'i2', 'I4', 'L128', 's50', 'S50', 'S50') -PrimaryKeys @('Dialog') -Directory $idtDirectory -Rows @(
    @('InstallOptions', '50', '50', '350', '166', '3', 'Instalar [ProductName]', 'Location', 'Install', 'Cancel'),
    @('BrowseFolder', '50', '50', '300', '178', '3', 'Escolher pasta', 'Volume', 'Select', 'Cancel'),
    @('InstallProgress', '50', '50', '350', '94', '1', 'Instalar [ProductName]', 'Label', '', ''),
    @('InstallComplete', '50', '50', '350', '117', '3', 'Instalar [ProductName]', 'Launch', 'Finish', 'Finish'),
    @('InstallFailed', '50', '50', '350', '96', '3', 'Instalar [ProductName]', 'Finish', 'Finish', 'Finish')
)

Write-Idt -Name 'Control' -Columns @('Dialog_', 'Control', 'Type', 'X', 'Y', 'Width', 'Height', 'Attributes', 'Property', 'Text', 'Control_Next', 'Help') -Types @('s72', 's50', 's20', 'i2', 'i2', 'i2', 'i2', 'I4', 'S50', 'L0', 'S50', 'L50') -PrimaryKeys @('Dialog_', 'Control') -Directory $idtDirectory -Rows @(
    @('InstallOptions', 'LocationLabel', 'Text', '14', '15', '320', '15', '3', '', 'Pasta de instalação', '', ''),
    @('InstallOptions', 'Location', 'PathEdit', '14', '32', '253', '17', '3', 'INSTALLFOLDER', '', 'Browse', ''),
    @('InstallOptions', 'Browse', 'PushButton', '275', '31', '61', '19', '3', '', 'Procurar...', 'Desktop', ''),
    @('InstallOptions', 'Desktop', 'CheckBox', '14', '67', '322', '16', '3', 'DESKTOPSHORTCUT', 'Criar atalho na área de trabalho', 'StartMenu', ''),
    @('InstallOptions', 'StartMenu', 'CheckBox', '14', '88', '322', '16', '3', 'STARTMENUSHORTCUT', 'Criar atalho no menu Iniciar', 'Install', ''),
    @('InstallOptions', 'Install', 'PushButton', '204', '131', '62', '19', '3', '', 'Instalar', 'Cancel', ''),
    @('InstallOptions', 'Cancel', 'PushButton', '274', '131', '62', '19', '3', '', 'Cancelar', 'Location', ''),
    @('BrowseFolder', 'Volume', 'DirectoryCombo', '14', '12', '224', '18', '655371', 'BROWSEFOLDERPATH', '', 'Up', ''),
    @('BrowseFolder', 'Up', 'PushButton', '245', '12', '41', '18', '3', '', 'Subir', 'Folders', ''),
    @('BrowseFolder', 'Folders', 'DirectoryList', '14', '36', '272', '79', '15', 'BROWSEFOLDERPATH', '', 'Path', ''),
    @('BrowseFolder', 'Path', 'PathEdit', '14', '122', '272', '16', '11', 'BROWSEFOLDERPATH', '', 'Select', ''),
    @('BrowseFolder', 'Select', 'PushButton', '155', '147', '61', '18', '3', '', 'Selecionar', 'Cancel', ''),
    @('BrowseFolder', 'Cancel', 'PushButton', '225', '147', '61', '18', '3', '', 'Cancelar', 'Volume', ''),
    @('InstallProgress', 'Label', 'Text', '14', '14', '322', '18', '3', '', 'Instalando o [ProductName]...', '', ''),
    @('InstallProgress', 'Progress', 'ProgressBar', '14', '39', '322', '14', '65537', '', '', '', ''),
    @('InstallComplete', 'Label', 'Text', '14', '15', '322', '15', '3', '', 'Instalação concluída.', '', ''),
    @('InstallComplete', 'Launch', 'CheckBox', '14', '42', '322', '16', '3', 'LAUNCHAPP', 'Abrir o [ProductName] ao concluir', 'Finish', ''),
    @('InstallComplete', 'Finish', 'PushButton', '274', '83', '62', '19', '3', '', 'Concluir', 'Launch', ''),
    @('InstallFailed', 'Label', 'Text', '14', '15', '322', '23', '3', '', 'A instalação foi interrompida por um erro.', '', ''),
    @('InstallFailed', 'Finish', 'PushButton', '274', '62', '62', '19', '3', '', 'Fechar', 'Finish', '')
)

Write-Idt -Name 'CheckBox' -Columns @('Property', 'Value') -Types @('s72', 'L64') -PrimaryKeys @('Property') -Directory $idtDirectory -Rows @(
    @('DESKTOPSHORTCUT', '1'),
    @('STARTMENUSHORTCUT', '1'),
    @('LAUNCHAPP', '1')
)

Write-Idt -Name 'ControlEvent' -Columns @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition', 'Ordering') -Types @('s72', 's50', 's50', 'l255', 'S255', 'I2') -PrimaryKeys @('Dialog_', 'Control_', 'Event', 'Argument', 'Condition') -Directory $idtDirectory -Rows @(
    @('InstallOptions', 'Browse', '[BROWSEFOLDERPATH]', 'INSTALLFOLDER', '1', '1'),
    @('InstallOptions', 'Browse', 'SpawnDialog', 'BrowseFolder', '1', '2'),
    @('InstallOptions', 'Install', 'SetTargetPath', 'INSTALLFOLDER', '1', '1'),
    @('InstallOptions', 'Install', '[DESKTOPSHORTCUT]', '0', 'NOT DESKTOPSHORTCUT', '2'),
    @('InstallOptions', 'Install', '[STARTMENUSHORTCUT]', '0', 'NOT STARTMENUSHORTCUT', '3'),
    @('InstallOptions', 'Install', 'EndDialog', 'Return', '1', '4'),
    @('InstallOptions', 'Cancel', 'EndDialog', 'Exit', '1', '1'),
    @('BrowseFolder', 'Up', 'DirectoryListUp', '0', '1', '1'),
    @('BrowseFolder', 'Select', 'SetTargetPath', '[BROWSEFOLDERPATH]', '1', '1'),
    @('BrowseFolder', 'Select', 'EndDialog', 'Return', '1', '2'),
    @('BrowseFolder', 'Cancel', 'Reset', '0', '1', '1'),
    @('BrowseFolder', 'Cancel', 'EndDialog', 'Return', '1', '2'),
    @('InstallComplete', 'Finish', 'MsiLaunchApp', ('[#' + $mainFileId + ']'), 'LAUNCHAPP = "1"', '1'),
    @('InstallComplete', 'Finish', 'EndDialog', 'Return', '1', '2'),
    @('InstallFailed', 'Finish', 'EndDialog', 'Return', '1', '1')
)

Write-Idt -Name 'EventMapping' -Columns @('Dialog_', 'Control_', 'Event', 'Attribute') -Types @('s72', 's50', 's50', 's50') -PrimaryKeys @('Dialog_', 'Control_', 'Event') -Directory $idtDirectory -Rows @(
    @('BrowseFolder', 'Volume', 'IgnoreChange', 'IgnoreChange'),
    @('InstallProgress', 'Progress', 'SetProgress', 'Progress')
)

Write-Idt -Name 'InstallUISequence' -Columns @('Action', 'Condition', 'Sequence') -Types @('s72', 'S255', 'I2') -PrimaryKeys @('Action') -Directory $idtDirectory -Rows @(
    @('FindRelatedProducts', '', '25'),
    @('LaunchConditions', '', '100'),
    @('AppSearch', '', '400'),
    @('UsePreviousInstallPath', 'PREVIOUSINSTALLPATH AND NOT INSTALLFOLDER', '410'),
    @('CostInitialize', '', '800'),
    @('FileCost', '', '900'),
    @('CostFinalize', '', '1000'),
    @('InstallOptions', 'UILevel = 5 AND NOT Installed', '1200'),
    @('InstallProgress', 'UILevel = 5 AND NOT Installed', '1250'),
    @('ExecuteAction', '', '1300'),
    @('InstallComplete', 'UILevel = 5 AND NOT Installed', '-1'),
    @('InstallFailed', 'UILevel = 5', '-3')
)
