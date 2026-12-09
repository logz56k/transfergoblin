Summary: RoboCopy & Mapping Folders to a Drive Letter
Purpose

This article explains how to use SUBST and RoboCopy together to copy or move files and folders when dealing with:

Very long network paths
NTFS path length limitations (260-character Path + Filename limit)
Large folder migrations between servers or file shares

The primary risk mitigation is to map long UNC paths to temporary drive letters before running RoboCopy.

Key Risk Management Points
1. Reduce Path Length Issues

Long folder paths can exceed Windows' NTFS path limit and cause copy failures.

Control:

Use SUBST to map long source and destination paths to short drive letters (Y: and X:).

Example:

SUBST Y: "\\server\source\very\long\path"
SUBST X: "\\server\destination\very\long\path"
 
2. RoboCopy Copies Folder Contents Only

The article highlights an important operational risk:

RoboCopy does not copy the source folder itself. It copies the contents of the source folder into the target location.

If the destination is an existing parent directory, files may be merged into unrelated content.

Control:

Create a dedicated destination folder before copying or moving.
Alternatively use an empty parent folder.

This prevents accidental placement of files into unrelated business data.

3. Choose Copy vs Move Carefully
Operation	Command	Risk
Copy	ROBOCOPY Y: X: /E	Source remains intact
Move	ROBOCOPY Y: X: /E /MOVE	Files removed from source after transfer

Risk Management Guidance:

Use Copy where validation is required before deleting source data.
Use Move only when authorised and the destination has been verified.
4. Clean Up Temporary Mappings

Once the transfer is complete, remove temporary drive mappings.

SUBST Y: /D
SUBST X: /D

Reason:

Prevents confusion later.
Removes temporary drive references.
Avoids reuse conflicts with other operations.
Standard Procedure
Step 1 - Map Source
SUBST Y: "\\SourcePath"
Step 2 - Map Destination
SUBST X: "\\DestinationPath"
Step 3 - Transfer Data

Copy:

ROBOCOPY Y: X: /E

Move:

ROBOCOPY Y: X: /E /MOVE
Step 4 - Remove Mappings
SUBST Y: /D
SUBST X: /D
Example Change Scenario

Source

\\Acopfs50\...\Training\ITS and Warsaw Induction Training Schedule

Destination

\\Acopfs50\...\ITRs\ITS and Warsaw Induction Training Schedule

If the destination folder does not already exist:

MKDIR "\\Acopfs50\...\ITRs\ITS and Warsaw Induction Training Schedule"

Then perform the RoboCopy operation.

Service Desk Guidance

Before running RoboCopy:

✅ Verify source and destination paths
✅ Confirm whether a copy or move is required
✅ Create the destination folder if data must remain logically separated
✅ Use SUBST to mitigate NTFS path-length issues
✅ Validate the copied content before deleting source data
✅ Remove temporary drive mappings after completion

Main Risk to Avoid

The biggest risk identified by the article is accidentally copying folder contents into an incorrect parent location, potentially mixing records with unrelated data. Creating a dedicated destination folder and validating paths before execution is the recommended control.