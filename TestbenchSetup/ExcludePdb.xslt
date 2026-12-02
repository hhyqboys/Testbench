<?xml version="1.0" encoding="utf-8"?>
<!--
  heat 目录收集后处理：
  1) 删除 Source / Name 以 .pdb 结尾的 Component（调试符号不进 MSI）
  2) 删除指向这些组件的 ComponentRef，避免链接期 WIX0094
-->
<xsl:stylesheet version="1.0"
                xmlns:xsl="http://www.w3.org/1999/XSL/Transform"
                xmlns:wix="http://wixtoolset.org/schemas/v4/wxs">
  <xsl:output method="xml" indent="yes" />

  <xsl:key name="keptComponent"
           match="wix:Component[not(wix:File/@Source[substring(., string-length(.) - 3) = '.pdb'] or wix:File/@Name[substring(., string-length(.) - 3) = '.pdb'])]"
           use="@Id" />

  <xsl:template match="@*|node()">
    <xsl:copy>
      <xsl:apply-templates select="@*|node()" />
    </xsl:copy>
  </xsl:template>

  <xsl:template match="wix:Component[wix:File/@Source[substring(., string-length(.) - 3) = '.pdb'] or wix:File/@Name[substring(., string-length(.) - 3) = '.pdb']]" />

  <xsl:template match="wix:ComponentRef[not(key('keptComponent', @Id))]" />

</xsl:stylesheet>