MAMBO v17 - BUILD INSTRUCTIONS

The project.assets.json file is generated locally by NuGet/.NET restore and should not be distributed inside the source archive.

Visual Studio 2022:
1. Extract the ZIP to a short folder, for example C:\Mambo_v17.
2. Open Mambo.sln.
3. In Solution Explorer, right-click the solution and select Restore NuGet Packages.
4. Select Build > Rebuild Solution.

Command line:
1. Install the .NET 8 SDK.
2. Run Restore_and_Build.bat.

If Visual Studio still shows NETSDK1004:
1. Close Visual Studio.
2. Delete any bin and obj folders inside the extracted project.
3. Reopen Mambo.sln.
4. Restore NuGet Packages and rebuild.
