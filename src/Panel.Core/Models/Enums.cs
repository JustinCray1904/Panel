namespace PanelApp.Core.Models;

public enum ComicFormat { Cbz = 0, Cbt = 1, Pdf = 2, Epub = 3, Image = 4 }
public enum ReadDirection { Ltr = 0, Rtl = 1 }
public enum FitMode { Page = 0, Width = 1, Height = 2 }
public enum PageLayout { Single = 0, Dual = 1, Scroll = 2 }
public enum Backdrop { Black = 0, White = 1, Night = 2 }
public enum ReadStatus { Unread, InProgress, Read }
public enum ScrollColumn { Narrow = 0, Medium = 1, Full = 2 }
