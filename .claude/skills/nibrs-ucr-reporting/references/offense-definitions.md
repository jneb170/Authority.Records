# NIBRS offense definitions

Transcribed from section 2.4 (Offense Definitions) of the FBI 2023.0 NIBRS User Manual (06/30/2023).
Offense 11D is written as Criminal Sexual Contact (called "Fondling" in the 2023.0 manual), the name given to it by the FBI 2025.0 NIBRS Technical Specification; all other wording is the 2023.0 manual's.

## How to read this file

- **Definition** is the manual's definition, verbatim, including the manual's own spelling and punctuation. **Classification notes** condense the manual's explanatory text.
- **Crime against** is taken from section 2.4 where it states one, otherwise from the Group A offense listing in section 2.3 of the same manual. The manual's Group B listing has no crime-against column, so Group B entries say "not stated in the manual".
- "Federal and tribal agencies only" marks the offenses the manual flags with an asterisk and a note that only federal and tribal law enforcement agencies may report them.
- Category sections follow the manual's order: Group A categories alphabetically, then Group B. The manual prints Sex Offenses under two headings (11A - 11D and 36A - 36B, 360); both are kept.
- `<!-- VERIFY: ... -->` comments mark places where the source text is unclear, with the source line number.
- Common crime names and statute titles are mapped to these codes in `offense-lookup-table.md`.

## Contents by offense code

Group A offenses:

- Animal Cruelty
  - [720 Animal Cruelty](#720-animal-cruelty)
- Arson
  - [200 Arson](#200-arson)
- Assault Offenses (13A - 13C)
  - [13A Aggravated Assault](#13a-aggravated-assault)
  - [13B Simple Assault](#13b-simple-assault)
  - [13C Intimidation](#13c-intimidation)
- Bribery
  - [510 Bribery](#510-bribery)
- Burglary/Breaking & Entering
  - [220 Burglary/Breaking & Entering](#220-burglarybreaking--entering)
- Commerce Violations (58A - 61B, 620)
  - [58A Import Violations (federal and tribal agencies only)](#58a-import-violations-federal-and-tribal-agencies-only)
  - [58B Export Violations (federal and tribal agencies only)](#58b-export-violations-federal-and-tribal-agencies-only)
  - [61A Federal Liquor Offenses (federal and tribal agencies only)](#61a-federal-liquor-offenses-federal-and-tribal-agencies-only)
  - [61B Federal Tobacco Offenses (federal and tribal agencies only)](#61b-federal-tobacco-offenses-federal-and-tribal-agencies-only)
  - [620 Wildlife Trafficking (federal and tribal agencies only)](#620-wildlife-trafficking-federal-and-tribal-agencies-only)
- Counterfeiting/Forgery
  - [250 Counterfeiting/Forgery](#250-counterfeitingforgery)
- Destruction/Damage/Vandalism of Property
  - [290 Destruction/Damage/Vandalism of Property (except Arson)](#290-destructiondamagevandalism-of-property-except-arson)
- Drug/Narcotic Offenses (35A - 35B)
  - [35A Drug/Narcotic Violations](#35a-drugnarcotic-violations)
  - [35B Drug Equipment Violations](#35b-drug-equipment-violations)
- Embezzlement
  - [270 Embezzlement](#270-embezzlement)
- Espionage
  - [103 Espionage (federal and tribal agencies only)](#103-espionage-federal-and-tribal-agencies-only)
- Extortion/Blackmail
  - [210 Extortion/Blackmail](#210-extortionblackmail)
- Fraud Offenses (except Counterfeiting/Forgery) (26A - 26H)
  - [26A False Pretenses/Swindle/Confidence Game](#26a-false-pretensesswindleconfidence-game)
  - [26B Credit Card/Automated Teller Machine Fraud](#26b-credit-cardautomated-teller-machine-fraud)
  - [26C Impersonation](#26c-impersonation)
  - [26D Welfare Fraud](#26d-welfare-fraud)
  - [26E Wire Fraud](#26e-wire-fraud)
  - [26F Identity Theft](#26f-identity-theft)
  - [26G Hacking/Computer Invasion](#26g-hackingcomputer-invasion)
  - [26H Money Laundering (federal and tribal agencies only)](#26h-money-laundering-federal-and-tribal-agencies-only)
- Fugitive Offenses (49A - 49C)
  - [49A Harboring Escapee/Concealing from Arrest (federal and tribal agencies only)](#49a-harboring-escapeeconcealing-from-arrest-federal-and-tribal-agencies-only)
  - [49B Flight to Avoid Prosecution (federal and tribal agencies only)](#49b-flight-to-avoid-prosecution-federal-and-tribal-agencies-only)
  - [49C Flight to Avoid Deportation (federal and tribal agencies only)](#49c-flight-to-avoid-deportation-federal-and-tribal-agencies-only)
- Gambling Offenses (39A - 39D)
  - [39A Betting/Wagering](#39a-bettingwagering)
  - [39B Operating/Promoting/Assisting Gambling](#39b-operatingpromotingassisting-gambling)
  - [39C Gambling Equipment Violations](#39c-gambling-equipment-violations)
  - [39D Sports Tampering](#39d-sports-tampering)
- Homicide Offenses (09A - 09C)
  - [09A Murder and Nonnegligent Manslaughter](#09a-murder-and-nonnegligent-manslaughter)
  - [09B Negligent Manslaughter](#09b-negligent-manslaughter)
  - [09C Justifiable Homicide (Not a Crime)](#09c-justifiable-homicide-not-a-crime)
- Human Trafficking Offenses (64A - 64B)
  - [64A Human Trafficking, Commercial Sex Acts](#64a-human-trafficking-commercial-sex-acts)
  - [64B Human Trafficking, Involuntary Servitude](#64b-human-trafficking-involuntary-servitude)
- Immigration Violations (30A - 30D)
  - [30A Illegal Entry into the United States (federal and tribal agencies only)](#30a-illegal-entry-into-the-united-states-federal-and-tribal-agencies-only)
  - [30B False Citizenship (federal and tribal agencies only)](#30b-false-citizenship-federal-and-tribal-agencies-only)
  - [30C Smuggling Aliens (federal and tribal agencies only)](#30c-smuggling-aliens-federal-and-tribal-agencies-only)
  - [30D Re-entry after Deportation (federal and tribal agencies only)](#30d-re-entry-after-deportation-federal-and-tribal-agencies-only)
- Kidnapping/Abduction
  - [100 Kidnapping/Abduction](#100-kidnappingabduction)
- Larceny/Theft Offenses (23A - 23H)
  - [23A Pocket-picking](#23a-pocket-picking)
  - [23B Purse-snatching](#23b-purse-snatching)
  - [23C Shoplifting](#23c-shoplifting)
  - [23D Theft From Building](#23d-theft-from-building)
  - [23E Theft From Coin-Operated Machine or Device](#23e-theft-from-coin-operated-machine-or-device)
  - [23F Theft From Motor Vehicle (except Theft of Motor Vehicle Parts or Accessories)](#23f-theft-from-motor-vehicle-except-theft-of-motor-vehicle-parts-or-accessories)
  - [23G Theft of Motor Vehicle Parts or Accessories](#23g-theft-of-motor-vehicle-parts-or-accessories)
  - [23H All Other Larceny](#23h-all-other-larceny)
- Motor Vehicle Theft
  - [240 Motor Vehicle Theft](#240-motor-vehicle-theft)
- Pornography/Obscene Material
  - [370 Pornography/Obscene Material](#370-pornographyobscene-material)
- Prostitution Offenses (40A - 40C)
  - [40A Prostitution](#40a-prostitution)
  - [40B Assisting or Promoting Prostitution](#40b-assisting-or-promoting-prostitution)
  - [40C Purchasing Prostitution](#40c-purchasing-prostitution)
- Robbery
  - [120 Robbery](#120-robbery)
- Sex Offenses (11A - 11D)
  - [11A Rape (except Statutory Rape)](#11a-rape-except-statutory-rape)
  - [11B Sodomy (Recoded to 11A Rape for Reporting Purposes)](#11b-sodomy-recoded-to-11a-rape-for-reporting-purposes)
  - [11C Sexual Assault With An Object (Recoded to 11A Rape for Reporting Purposes)](#11c-sexual-assault-with-an-object-recoded-to-11a-rape-for-reporting-purposes)
  - [11D Criminal Sexual Contact](#11d-criminal-sexual-contact)
- Sex Offenses (36A - 36B, 360)
  - [36A Incest](#36a-incest)
  - [36B Statutory Rape](#36b-statutory-rape)
  - [360 Failure to Register as a Sex Offender (federal and tribal agencies only)](#360-failure-to-register-as-a-sex-offender-federal-and-tribal-agencies-only)
- Stolen Property Offenses
  - [280 Stolen Property Offenses](#280-stolen-property-offenses)
- Treason
  - [101 Treason (federal and tribal agencies only)](#101-treason-federal-and-tribal-agencies-only)
- Weapon Law Violations (520 - 526)
  - [520 Weapon Law Violations](#520-weapon-law-violations)
  - [521 Violation of National Firearms Act of 1934 (federal and tribal agencies only)](#521-violation-of-national-firearms-act-of-1934-federal-and-tribal-agencies-only)
  - [522 Weapons of Mass Destruction (federal and tribal agencies only)](#522-weapons-of-mass-destruction-federal-and-tribal-agencies-only)
  - [526 Explosives (federal and tribal agencies only)](#526-explosives-federal-and-tribal-agencies-only)

Group B offenses:

- Curfew/Loitering/Vagrancy Violations
  - [90B Curfew/Loitering/Vagrancy Violations](#90b-curfewloiteringvagrancy-violations)
- Disorderly Conduct
  - [90C Disorderly Conduct](#90c-disorderly-conduct)
- Driving Under the Influence
  - [90D Driving Under the Influence](#90d-driving-under-the-influence)
- Family Offenses, Nonviolent
  - [90F Family Offenses, Nonviolent](#90f-family-offenses-nonviolent)
- Liquor Law Violations
  - [90G Liquor Law Violations (except Driving Under the Influence)](#90g-liquor-law-violations-except-driving-under-the-influence)
- Trespass of Real Property
  - [90J Trespass of Real Property](#90j-trespass-of-real-property)
- Bond Default
  - [90K Bond Default (federal and tribal agencies only)](#90k-bond-default-federal-and-tribal-agencies-only)
- Federal Resource Violations
  - [90L Federal Resource Violations (federal and tribal agencies only)](#90l-federal-resource-violations-federal-and-tribal-agencies-only)
- Perjury
  - [90M Perjury (federal and tribal agencies only)](#90m-perjury-federal-and-tribal-agencies-only)
- All Other Offenses
  - [90Z All Other Offenses](#90z-all-other-offenses)

## General rules for all offenses

- NIBRS definitions are standardized, generic definitions used to translate crime into the common UCR language regardless of the title an offense has under state or local law or United States titles and statutes. The manual says they are not intended for charging persons with crimes.
- The definitions are based on the common-law definitions in Black's Law Dictionary and those used in the NCIC 2000 Uniform Offense Classifications. Because most states base their statutes on the common-law definitions, state statutes should fit the corresponding NIBRS classifications even though they vary in specifics.
- State statute broader than the NIBRS definition: if a state statute for an offense includes additional offenses that do not fit the NIBRS offense definition, report the nonconforming offenses according to their NIBRS offense classifications. Example: some states word their larceny statutes so broadly that they include Embezzlement; an Embezzlement committed in such a state is reported as Embezzlement, not Larceny/Theft.
- Unusual situations: consider the nature of the crime along with the guidelines provided. The Offense Lookup Table (section 2.5) also aids classification, and agencies can contact the FBI's UCR Program Office.
- Group A: "There are 28 Group A offense categories made up of 71 Group A offenses."
- Group B: "There are 10 Group B crime categories encompassing offenses not considered Group A offenses."

## Animal Cruelty

### 720 Animal Cruelty
- **Crime against:** Society
- **Group:** A
- **Definition:** "Intentionally, knowingly, or recklessly taking an action that mistreats or kills any animal without just cause, such as torturing, tormenting, mutilation, maiming, poisoning, or abandonment. Included are instances of duty to provide care, e.g., shelter, food, water, care if sick or injured; transporting or confining an animal to fight with another; inflicting excessive or repeated unnecessary pain or suffering, e.g., uses objects to beat or injure an animal. This definition does not include proper maintenance of animals for show or sport; use of animals for food, lawful hunting, fishing or trapping."
- **Classification notes:**
  - Data elements: enter at least one but no more than three types of activity (simple/gross neglect, organized abuse, intentional abuse or torture, or animal sexual abuse) in Data Element 12 (Type Criminal Activity/Gang Information).

## Arson

### 200 Arson
- **Crime against:** Property
- **Group:** A
- **Definition:** "To unlawfully and intentionally damage or attempt to damage any real or personal property of another person or entity by fire or incendiary device."
- **Classification notes:**
  - Report only fires determined through investigation to have been unlawfully and intentionally set. Include attempts to burn. Do not include fires of suspicious or unknown origin.
  - Report one incident for each distinct Arson operation originating within the agency's jurisdiction. If a fire started by Arson in one jurisdiction spreads to another jurisdiction and destroys property, the agency in whose jurisdiction the fire started reports the incident and all dollar value damage.
  - If a fire marshal collects Arson-related incident information, the agency having jurisdiction gathers the information from the fire marshal and reports it with its monthly submission (unless the fire marshal has a valid UCR ORI).
  - Arson-related deaths and injuries of police officers and firefighters are excluded, unless determined to be willful Murders or assaults, due to the hazardous nature of these professions.
  - Structures deemed abandoned but arson-related are collected within this category.
  - Data elements: type of property burned in Data Element 15 (Property Description); value of property burned in Data Element 16 (Value of Property), which includes incidental damage resulting from fighting the fire.

## Assault Offenses (13A - 13C)

- **Category definition:** "An unlawful attack by one person upon another."
- **Category notes:**
  - Factors to consider when classifying assaults: (1) the type of weapon employed or the use of an object as a weapon; (2) the seriousness of the injury; (3) the intent and capability of the assailant to cause serious injury.
  - The weapons used or the extent of the injury sustained typically are the deciding factors in distinguishing Aggravated from Simple Assault. Only in a very limited number of instances should it be necessary to examine the intent and capability of the assailant.
  - Weapon: "A weapon can be a gun, knife or anything that could be used to harm someone else (a broken glass bottle, rocks, a shoe, etc.)"
  - Prosecution policies in a jurisdiction should not influence classification or reporting. Classify assaults according to the standard UCR definitions, regardless of whether the offenses are termed misdemeanors or felonies by local definitions.
  - By definition there can be no attempted assaults, only completed assaults. Enter C = Completed for all Assault Offenses in Data Element 7 (Offense Attempted/Completed).

### 13A Aggravated Assault
- **Crime against:** Person
- **Group:** A
- **Definition:** "An unlawful attack by one person upon another wherein the offender uses a dangerous weapon or displays it in a threatening manner or the victim suffers obvious severe or aggravated bodily injury, or where there was a risk for serious injury/intent to seriously injure."
- **Classification notes:**
  - The definition is followed by this list: "Apparent broken bones, loss of teeth, possible internal injury, severe laceration, or loss of consciousness." <!-- VERIFY: sentence fragment in the source; it reads as the injuries that count as obvious severe or aggravated bodily injury (the same list is inside the 13B definition), source line 1217 -->
  - Strangulation (choking) may be difficult to determine; common signs include loss of consciousness/blacking out; petechiae (small broken blood vessels) of the eyes, earlobes, or scalp; bruising/marks on the neck; respiratory distress; nausea/vomiting; light headedness; or involuntary urination and/or defecation.
  - NIBRS considers Mace and pepper spray to be weapons.
  - Severe laceration: "A severe laceration is one that should receive medical attention."
  - Loss of consciousness: "A loss of consciousness must be the direct result of force inflicted on the victim by the offender."

### 13B Simple Assault
- **Crime against:** Person
- **Group:** A
- **Definition:** "An unlawful physical attack by one person upon another where neither the offender displays a dangerous weapon, nor the victim suffers obvious severe or aggravated bodily injury involving apparent broken bones, loss of teeth, possible internal injury, severe laceration, or loss of consciousness."
- **Classification notes:**
  - Includes offenses such as minor assault, hazing, assault and battery, and injury caused by culpable negligence or attempts to do so.

### 13C Intimidation
- **Crime against:** Person
- **Group:** A
- **Definition:** "To unlawfully place another person in reasonable fear of harm through the use of threatening words and/or other conduct without displaying a dangerous weapon or subjecting the victim to an actual physical attack."
- **Classification notes:**
  - Includes stalking.
  - The offender can make threats in person, over the telephone, or in writing.

## Bribery

### 510 Bribery
- **Crime against:** Property
- **Group:** A
- **Definition:** "The offering, giving, receiving, or soliciting anything of value (e.g., a bribe, gratuity, or kickback) to sway the judgement or action of a person in a position of trust or influence."
- **Classification notes:**
  - "Anything of value" includes, in addition to bribes, gratuities, and kickbacks, favors or anything else used illegally to influence the outcome of something governed by law, fair play, contractual agreement, or any other guideline.
  - The offering, giving, receiving, or soliciting of the bribe would bring the outcome of an event outside any realm of reasonableness, the result of which could be predicted based on the offering or influence given to the person(s) in a position to render decisions.
  - Excludes sports bribery (changing the outcome of a sporting contest or event). Report that under Gambling Offenses as Sports Tampering, not Bribery.

## Burglary/Breaking & Entering

### 220 Burglary/Breaking & Entering
- **Crime against:** Property
- **Group:** A
- **Definition:** "The unlawful entry into a building or some other structure to commit a felony or a theft."
- **Classification notes:**
  - Classify as burglary the offenses locally known as Burglary (any degree), unlawful entry with intent to commit a larceny or felony, breaking and entering with intent to commit a larceny, housebreaking, and safecracking.
  - Larceny/Theft is an element of Burglary: do not report the Larceny as a separate offense if it is associated with the unlawful entry of a structure.
  - The element of trespass is essential to the offense.
  - Structure: "By definition, a structure has four walls, a roof, and a door (e.g., apartment, barn, cabin, church, condominium, dwelling house, factory, garage, house trailer or houseboat if used as a permanent dwelling, mill, office, outbuilding, public building, railroad car, room, school, stable, vessel or ship, warehouse)." Also: "A structure is also any house trailer or other mobile unit permanently fixed as an office, residence, or storehouse."
  - Not a structure: "a tent, tent trailer, motor-home, house trailer, or any other mobile unit used for recreational purposes is not a structure." Illegal entry of such a mobile unit, followed by a felony, theft, or attempt to commit a felony or theft, is classified as larceny, not burglary.
  - Hotel Rule: applies to burglaries of hotels, motels, lodging houses, or other places where lodging of transients is the main purpose. If a number of units under a single manager are the object of a Burglary and the manager, rather than the individual tenants/renters, will most likely report the offenses to the police, report the Burglary as a single incident. Examples: burglaries of multiple rental hotel rooms, rooms in "flop" houses, rooms in a youth hostel, and units in a motel.
  - Separate incidents: if multiple occupants rent or lease individual living or working areas in a building for a period of time that precludes the tenancy from being classified as transient, and the occupants would most likely report the individual burglaries separately, submit the burglaries as separate incidents. Examples: burglaries of multiple apartments in an apartment house, offices of a number of commercial firms in a business building, offices of separate professionals within one building, and rooms in a college dormitory.
  - The manual notes that burglaries of temporary rental storage facilities (e.g., mini-storage and self-storage buildings) can pose reporting questions. When a question arises as to whether a type of structure comes within the Burglary definition, examine the nature of the crime and use the examples as guidance.
  - Data elements: when a hotel, motel, inn, other temporary lodging, or a rental storage facility is the object of a Burglary, report the number of premises (e.g., rooms, suites, units, or storage compartments) in Data Element 10 (Number of Premises Entered). For all Burglary offenses, report the method of entry in Data Element 11 (Method of Entry) as F = Force or N = No Force.
  - Forced entry: the offender uses force of any degree or a mechanical contrivance of any kind (e.g., a passkey or skeleton key) to unlawfully enter a building or other structure. Unforced entry: the offender achieves unlawful entry without force through an unlocked door or window. If both forced and unforced entries are involved, enter F = Force.
  - Incidental damage resulting from a Burglary (e.g., a forced door, broken window, hole in the wall, or dynamited safe) is reported only if the reporting agency deems the amount of damage substantial; if so, report the damage under Destruction/Damage/Vandalism of Property.
  - Classify according to NIBRS definitions, not federal, state, or local codes. Although some jurisdictions categorize a Shoplifting or a Theft From an Automobile as Burglary, the UCR Program considers these Larcenies. Thefts from an Automobile (whether locked or not), Shoplifting from commercial establishments, and Thefts from Coin Boxes or Coin-Operated Machines (including machines that accept paper bills) do not involve unlawful entry of a structure, so no Burglary occurred.

## Commerce Violations (58A - 61B, 620)

The manual gives no category definition.

### 58A Import Violations (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "To knowingly or willfully defraud the United States by smuggling, importing, or clandestinely introducing merchandise that should have been invoiced, received, bought, sold, or facilitate the transportation, the concealment, or sale of such merchandise after importation."
- **Classification notes:**
  - The manual states "Import Violations is a Crime Against Society."
  - Only federal and tribal law enforcement agencies may report 58A Import Violations.

### 58B Export Violations (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "To knowingly or willfully defraud the United States by smuggling, exporting, or clandestinely distributing merchandise that should have been invoiced, received, bought, sold, or facilitate the transportation, the concealment, or sale of such merchandise after exportation."
- **Classification notes:**
  - The manual states "Export Violations is a Crime Against Society."
  - Only federal and tribal law enforcement agencies may report 58B Export Violations.

### 61A Federal Liquor Offenses (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "The unlawful production (using an unregistered still), transportation (without proper bill of lading), receipt, distribution, or smuggling of distilled spirits on which federal tax has not been paid. Acting as a distiller, a winery, or a wholesaler of distilled spirits, wine, or malt beverages without a federal permit."
- **Classification notes:**
  - The manual states "Federal Liquor Violations is a Crime Against Society."
  - Only federal and tribal law enforcement agencies may report 61A Federal Liquor Offenses.

### 61B Federal Tobacco Offenses (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "The unlawful possession and/or distribution of contraband tobacco products; including any quantity of cigarettes in excess of 10,000 or other tobacco products if the cigarettes/products bear no evidence of the payment of applicable state taxes in the state where the cigarettes are found. Engaging in interstate commerce in tobacco products without registering with, and reporting to, the federal government and applicable state tax administrators."
- **Classification notes:**
  - The manual states "Federal Tobacco Violations is a Crime Against Society."
  - Only federal and tribal law enforcement agencies may report 61B Federal Tobacco Offenses.

### 620 Wildlife Trafficking (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "The poaching or other illegal taking of protected or managed species and the illegal trade in wildlife and their related parts and products."
- **Classification notes:**
  - The manual states "Wildlife Trafficking is a Crime Against Society."
  - Only federal and tribal law enforcement agencies may report 620 Wildlife Trafficking.

## Counterfeiting/Forgery

### 250 Counterfeiting/Forgery
- **Crime against:** Property
- **Group:** A
- **Definition:** "The altering, copying, or imitating of something, without authority or right, with the intent to deceive or defraud by passing the copy or thing altered or imitated as that which is original or genuine, or the selling, buying, or possession of an altered, copied, or imitated thing with the intent to deceive or defraud."
- **Classification notes:**
  - Most states treat Counterfeiting and Forgery as allied offenses. The category includes: altering and forging public and other records; making, altering, forging or counterfeiting bills, notes, drafts, tickets, checks, credit cards, etc.; forging wills, deeds, notes, bonds, seals, trademarks, etc.; counterfeiting coins, plates, banknotes, checks, etc.; possessing forged or counterfeit instruments; erasures; signing the name of another or fictitious person with intent to defraud; using forged labels; possession, manufacture, etc., of counterfeiting apparatus; and selling goods with altered, forged, or counterfeit trademarks.
  - Although Counterfeiting/Forgery offenses can involve elements of Fraud, the UCR Program treats them separately.
  - Data elements: enter the type of activity (publishing, distributing, selling, buying, possessing, or transporting) in Data Element 12 (Type Criminal Activity/Gang Information) and the type of property altered, counterfeited, or forged in Data Element 15 (Property Description).
  - If the Counterfeiting/Forgery offense is completed, Type Property Loss/Etc. can only be 3 = Counterfeited/Forged, 5 = Recovered, or 6 = Seized. Items the offender obtained by passing a forged or counterfeit instrument are therefore not reported under this offense.
  - Companion Fraud offense: when a forged or counterfeited instrument is passed to obtain items, an additional Fraud offense should accompany the Counterfeiting/Forgery so the fraudulently obtained items are captured.
  - Example: a man buys a $400 television and a $300 DVD player (retail value) at a department store with a forged check. Report offense 250 Counterfeiting/Forgery with Type Property Loss/Etc. 3 = Counterfeited/Forged and Property Description 21 = Negotiable Instruments ($700), and also offense 26A with Type Property Loss/Etc. 7 = Stolen/Etc., Property Description 26 = Radios/TVs/DVDs, and Value of Property $550 (wholesale value).
  - From the same example: the forged check was a non-negotiable instrument with no monetary value until it was passed to the manager and the manager countersigned it for deposit, at which point it became a negotiable instrument. Although the forged check was written for $700, the wholesale value of the stolen property ($550) is what is reported for the stolen items. Properly countersigned checks, even if done in a fraudulent manner, are considered negotiable instruments for UCR reporting purposes.

## Destruction/Damage/Vandalism of Property

### 290 Destruction/Damage/Vandalism of Property (except Arson)
- **Crime against:** Property
- **Group:** A
- **Definition:** "To willfully or maliciously destroy, damage, deface, or otherwise injure any public or private property without the consent of the owner or the person having custody or control of it."
- **Classification notes:**
  - General rule: report this offense only if the agency deems substantial damage to property has occurred, e.g., major structural damage, property damage generally classified as a felony destruction of property. Do not report insubstantial damage, such as a broken window or other minor damage.
  - Whether the damage was substantial is left to the discretion of the reporting agency; it should not require burdensome damage assessments.
  - Incidental damage resulting from another offense (e.g., Burglary or Robbery) is reported under this offense only if the agency deems the amount of damage to be substantial.
  - For Arson, incidental damage resulting from fighting the fire is included as part of the loss caused by burning.

## Drug/Narcotic Offenses (35A - 35B)

- **Category definition:** "The violation of laws prohibiting the production, distribution, and/or use of certain controlled substances and the equipment or devices utilized in their preparation and/or use."
- **Category notes:**
  - Data elements: enter the type of activities (up to three: cultivating, manufacturing, distributing, selling, buying, using, possessing, transporting, or importing) in Data Element 12 (Type Criminal Activity/Gang Information).

### 35A Drug/Narcotic Violations
- **Crime against:** Society
- **Group:** A
- **Definition:** "The unlawful cultivation, manufacture, distribution, sale, purchase, use, possession, transportation, or importation of any controlled substance."
- **Classification notes:**
  - Data elements: do not enter a value in Data Element 16 (Value of Property) for drugs or narcotics seized, because the street value is difficult to determine. Report the type of drug or narcotic in Data Element 20 (Suspected Drug Type), the quantity in Data Element 21 (Estimated Drug Quantity), and the type of measurement (e.g., kilograms or liquid ounces) in Data Element 22 (Type Drug Measurement).

### 35B Drug Equipment Violations
- **Crime against:** Society
- **Group:** A
- **Definition:** "The unlawful manufacture, sale, purchase, possession, or transportation of equipment or devices utilized in preparing and/or using drugs or narcotics."
- **Classification notes:**
  - Covers cases involving drug paraphernalia, equipment, chemicals, illegal labs, etc.
  - Statutes and codes may vary in the description of unlawful equipment or paraphernalia involved with drugs/narcotics.

## Embezzlement

### 270 Embezzlement
- **Crime against:** Property
- **Group:** A
- **Definition:** "The unlawful misappropriation by an offender to his/her own use or purpose of money, property, or some other thing of value entrusted to his/her care, custody, or control."
- **Classification notes:**
  - In general, an employer/employee or legal agent relationship must exist for Embezzlement to occur.
  - Typically, the victims of these offenses are businesses, financial institutions, etc.
  - Data elements: enter the type of victim in Data Element 25 (Type of Victim) (e.g., financial institution, business, government, individual, religious organization, society/public, and other).

## Espionage

### 103 Espionage (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "The act of obtaining, delivering, transmitting, communicating, or receiving national security or national defense information with an intent, or reason to believe, that the information may be used to the injury of the United States or to the advantage of any foreign nation."
- **Classification notes:**
  - Only federal and tribal law enforcement agencies may report 103 Espionage offenses.

## Extortion/Blackmail

### 210 Extortion/Blackmail
- **Crime against:** Property
- **Group:** A
- **Definition:** "To unlawfully obtain money, property, or any other thing of value, either tangible or intangible, through the use or threat of force, misuse of authority, threat of criminal prosecution, threat of destruction of reputation or social standing, or through other coercive means."
- **Classification notes:**
  - Classified as a Crime Against Property even though persons are involved or victimized, because the object of the crime is to obtain money, property, or intangibles (e.g., reputation).
  - Extortion versus Robbery: Extortion includes offenses where the offender made threats in non-confrontational circumstances and the victim is not in fear of immediate harm. If during a demand for money, property, etc., there is a personal confrontation between the victim and offender and the offender has the opportunity to carry out the threat of force or violence immediately, report the offense as robbery.
  - Intangibles: "Intangibles are anything a person cannot perceive by the sense of touch. They can be a benefit (a right or privilege, a promotion, enhanced reputation, etc.) or a detriment (the loss of reputation, injured feelings, etc.)."
  - Data elements: if the Extortion/Blackmail produced an intangible benefit (i.e., advantage or disadvantage), enter it in Data Element 15 (Property Description) as 66 = Identity-Intangible (provided the agency has updated property descriptions) or 77 = Other. 77 = Other should only be used for identity intangibles when an agency has not programmed the new property descriptions.

## Fraud Offenses (except Counterfeiting/Forgery) (26A - 26H)

- **Category definition:** "The intentional perversion of the truth for the purpose of inducing another person or other entity in reliance upon it to part with something of value or to surrender a legal right."
- **Category notes:**
  - Fraud versus Larceny: both can involve theft; the method used to steal differentiates the two. "Fraud is achieved through deceit or lying; larceny, is the physical taking of something."
  - By definition, Fraud involves either the offender receiving a benefit or the victim incurring a detriment. The benefit or detriment can be tangible or intangible. "Intangibles are anything a person cannot perceive by the sense of touch. They can be a benefit (a right or privilege, a promotion, enhanced reputation, etc.) or a detriment (the loss of reputation, injured feelings, etc.)." Example: a person impersonates a doctor to gain entrance to a restricted area of a hospital; the benefit to the offender (entry to the restricted area) is an intangible.
  - The only fraud-related violations not reported under Fraud Offenses are Counterfeiting/Forgery, which have their own offense classification.
  - Rented or loaned property not returned: when an offender rents something of value (e.g., equipment or an automobile) for a time but does not return it, classify the offense (conversion of goods lawfully possessed by a bailee) as Fraud and not Larceny. The offender originally had lawful possession of the property (it was rented or loaned) and through deceit (a promise to return it) kept the property.
  - Gasoline taken without paying, self-service station: classify as 23H All Other Larceny. The victim made no contract or agreement for payment with the offender.
  - Gasoline taken without paying, full-service station: classify as 26A False Pretenses/Swindle/Confidence Game. The individual asked someone to provide a service and product and failed to pay for it (a tacit agreement for product and services rendered).
  - Most specific subcategory: report the most specific subcategory of fraud whenever the circumstances fit the definition of more than one subcategory. Example: many frauds fit the definition of False Pretenses/Swindle/Confidence Game, but if the offender used a credit card to perpetrate the fraud, classify the offense as Credit Card/Automated Teller Machine Fraud.

### 26A False Pretenses/Swindle/Confidence Game
- **Crime against:** Property
- **Group:** A
- **Definition:** "The intentional misrepresentation of existing fact or condition or the use of some other deceptive scheme or device to obtain money, goods, or other things of value. Only includes fraud offenses that do not fit any of the definitions of the specific subcategories of fraud."
- **Classification notes:**
  - False pretenses: the premeditated and calculated act that misrepresents the facts or a situation in order to defraud.
  - Swindling: cheating and defrauding grossly with deliberate artifice. Also described as the acquisition of personal or movable property, money, or instrument of writing conveying or securing a valuable right, by means of some false or deceitful pretense or device, or fraudulent representation, with intent to appropriate the same to use of the party so acquiring, or of destroying or impairing the rights of the party justly entitled to the same.
  - Confidence game: a swindle in which the swindler gains the confidence of the person being swindled.
  - Used for a gasoline drive-off from a full-service station (see the category notes) and as the companion Fraud offense in the manual's forged-check example under 250 Counterfeiting/Forgery.

### 26B Credit Card/Automated Teller Machine Fraud
- **Crime against:** Property
- **Group:** A
- **Definition:** "The unlawful use of a credit/debit card, credit/debit card number, or automatic teller machine for fraudulent purposes."
- **Classification notes:**
  - Does not apply to the theft of a credit/debit card but rather to its fraudulent use.

### 26C Impersonation
- **Crime against:** Property
- **Group:** A
- **Definition:** "Unlawfully representing one’s position and acting in the character or position to deceive others and thereby gain a profit or advantage, or enjoy some right or privilege."
- **Classification notes:**
  - If a credit card number is fraudulently used, report 26B (the manual writes "26B = Credit Card Fraud").
  - Example: to receive special discounts from a business, an individual who is not a military service member puts on a military uniform and enters the business, impersonating a service member to receive a discount.
  - Versus Identity Theft (26F): when impersonating another person, the offender would not be in possession of another person's personal data.

### 26D Welfare Fraud
- **Crime against:** Property
- **Group:** A
- **Definition:** "The use of deceitful statements, practices, or devices to unlawfully obtain welfare benefits."
- **Classification notes:**
  - Includes electronic benefit transfer (EBT) card when utilized with a welfare transaction.

### 26E Wire Fraud
- **Crime against:** Property
- **Group:** A
- **Definition:** "The use of an electric or electronic communications facility to intentionally transmit a false and/or deceptive message in furtherance of a fraudulent activity."
- **Classification notes:**
  - Applies to cases where telephone, teletype, computers, e-mail, text messages, etc., are used in the commission or furtherance of a fraud.
  - Example: someone uses a computer to order products through a fraudulent online auction site and pays for the products but never receives them; classify as 26E Wire Fraud.

### 26F Identity Theft
- **Crime against:** Property
- **Group:** A
- **Definition:** "Wrongfully obtaining and/or using another person’s personal data (e.g., name and date of birth, Social Security number, driver’s license number)."
- **Classification notes:**
  - Includes opening a credit card, bank account, etc. using a person's information.
  - Not to be confused with Impersonation (26C), which is falsely acting in the character or position to unlawfully deceive others to gain a profit or advantage; when impersonating another person, the offender would not be in possession of another person's personal data.

### 26G Hacking/Computer Invasion
- **Crime against:** Property
- **Group:** A
- **Definition:** "Gaining access to another person’s or institution’s computer software, hardware, or networks without authorized permissions."
- **Classification notes:**
  - The manual gives no explanatory text beyond the definition.

### 26H Money Laundering (federal and tribal agencies only)
- **Crime against:** Society (section 2.4 states "Money Laundering is a Crime Against Society with Property."; the section 2.3 listing says Society)
- **Group:** A
- **Definition:** "The process of transforming the profits of a crime into a legitimate asset."
- **Classification notes:**
  - Only federal and tribal law enforcement agencies may report 26H Money Laundering.

## Fugitive Offenses (49A - 49C)

The manual gives no category definition. The category heading itself carries the federal and tribal asterisk.

### 49A Harboring Escapee/Concealing from Arrest (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "To harbor or conceal any person for whose arrest, a warrant or process has been issued, so as to prevent the fugitive's discovery and arrest, after having notice or knowledge that a warrant or process has been issued for the fugitive's apprehension."
- **Classification notes:**
  - Only federal and tribal law enforcement agencies may report 49A Harboring Escapee/Concealing from Arrest.

### 49B Flight to Avoid Prosecution (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "To knowingly leave the jurisdiction where charges were filed with intent to avoid prosecution, custody, confinement, or to avoid giving testimony in any criminal proceedings."
- **Classification notes:**
  - Only federal and tribal law enforcement agencies may report 49B Flight to Avoid Prosecution.

### 49C Flight to Avoid Deportation (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "To knowingly leave the jurisdiction with intent to avoid deportation."
- **Classification notes:**
  - Only federal and tribal law enforcement agencies may report 49C Flight to Avoid Deportation.

## Gambling Offenses (39A - 39D)

- **Category definition:** "To unlawfully bet or wager money or something else of value; assist, promote, or operate a game of chance for money or some other stake; possess or transmit wagering information; manufacture, sell, purchase, possess, or transport gambling equipment, devices, or goods; or tamper with the outcome of a sporting event or contest to gain a gambling advantage."
- **Category notes:**
  - Gambling Offenses depend on the violation of locally established statutes. In areas where gambling is legal, report gambling offenses only if they violate the statutes of the jurisdiction.
  - Data elements: if a seizure is involved, enter the type of property seized (e.g., money or gambling equipment) in Data Element 15 (Property Description) and its value in Data Element 16 (Value of Property).

### 39A Betting/Wagering
- **Crime against:** Society
- **Group:** A
- **Definition:** "To unlawfully stake money or something else of value on the happening of an uncertain event or on the ascertainment of a fact in dispute."
- **Classification notes:**
  - The manual gives no explanatory text beyond the definition.

### 39B Operating/Promoting/Assisting Gambling
- **Crime against:** Society
- **Group:** A
- **Definition:** "To unlawfully operate, promote, or assist in the operation of a game of chance, lottery, or other gambling activity."
- **Classification notes:**
  - Includes bookmaking, numbers running, transmitting wagering information, etc.

### 39C Gambling Equipment Violations
- **Crime against:** Society
- **Group:** A
- **Definition:** "To unlawfully manufacture, sell, buy, possess, or transport equipment, devices, and/or goods used for gambling purposes."
- **Classification notes:**
  - Gambling paraphernalia is another name for such equipment.
  - Data elements: enter the type of activity (manufacturing, selling, buying, possessing, or transporting) in Data Element 12 (Type Criminal Activity/Gang Information).

### 39D Sports Tampering
- **Crime against:** Society
- **Group:** A
- **Definition:** "To unlawfully alter, meddle in, or otherwise interfere with a sporting contest or event for the purpose of gaining a gambling advantage."
- **Classification notes:**
  - Includes engaging in Bribery for gambling purposes. Example: if an offender bribed a jockey to lose a horse race, report the offense as Sports Tampering, not Bribery.

## Homicide Offenses (09A - 09C)

- **Category definition:** "The killing of one human being by another."
- **Category notes:**
  - Data elements: report the circumstances of a homicide in Data Element 31 (Aggravated Assault/Homicide Circumstances).

### 09A Murder and Nonnegligent Manslaughter
- **Crime against:** Person
- **Group:** A
- **Definition:** "The willful (nonnegligent) killing of one human being by another."
- **Classification notes:**
  - General rule: classify in this category any death due to injuries received in a fight, argument, quarrel, assault, or commission of a crime.
  - Even where offenders are charged with lesser offenses (e.g., negligent manslaughter), report murder and nonnegligent manslaughter if the killing was willful or intentional.
  - Do not classify as murder and nonnegligent manslaughter: suicides, traffic fatalities (including those involving driving under the influence), fetal deaths, assaults to murder, attempted murders, or accidental deaths.
  - A victim dying of a heart attack as a result of a crime being committed against them does not meet the criteria for this offense.
  - The findings of a court, coroner's inquest, etc., should not influence the reporting of offenses in this category.

### 09B Negligent Manslaughter
- **Crime against:** Person
- **Group:** A
- **Definition:** "The killing of another person through gross negligence."
- **Classification notes:**
  - The definition is followed by this list: "Killings resulting from hunting accidents, gun cleaning, children playing with guns, and traffic accidents associated with driving under the influence, distracted driving (using a cell/smartphone), and reckless driving traffic fatalities." <!-- VERIFY: sentence fragment in the source; it reads as the kinds of killing included in 09B, source line 1790 -->
  - Does not include deaths of persons due to their own negligence, accidental deaths not resulting from gross negligence, and accidental traffic fatalities.

### 09C Justifiable Homicide (Not a Crime)
- **Crime against:** Not a Crime
- **Group:** A
- **Definition:** "The killing of a perpetrator of a serious criminal offense by a law enforcement officer in the line of duty, or the killing, during the commission of a serious criminal offense, of the offender by a private individual."
- **Classification notes:**
  - By definition, Justifiable Homicide always occurs in conjunction with a serious criminal offense (i.e., a felony or high misdemeanor).
  - The crime that was being committed when the Justifiable Homicide took place must be reported as a separate incident. The definition of an incident requires all offenders to act in concert; the criminal who was killed and the police officer or civilian who killed him did not act in concert. Justifiable Homicide cases therefore involve at least two incidents rather than one.
  - If the "justified" killer committed another offense in connection with the Justifiable Homicide (e.g., illegal possession of the gun he/she used), report a third incident.
  - Data elements: report the additional circumstances in Data Element 32 (Additional Justifiable Homicide Circumstances).

## Human Trafficking Offenses (64A - 64B)

- **Category definition:** "The inducement of a person to perform a commercial sex act, or labor, or services, through force, fraud, or coercion."
- **Category notes:**
  - Human trafficking has also occurred if a person under 18 years of age has been induced, or enticed, regardless of force, fraud, or coercion, to perform a commercial sex act.

### 64A Human Trafficking, Commercial Sex Acts
- **Crime against:** Person
- **Group:** A
- **Definition:** "Inducing a person by force, fraud, or coercion to participate in commercial sex acts, or in which the person induced to perform such act(s) has not attained 18 years of age."
- **Classification notes:**
  - All juveniles should be considered a victim of human trafficking if considered to be induced to perform commercial sex acts.
  - Human trafficking involves "exploitation" of the individual. The manual adds: "Not every human trafficking incident should be based on the commercial sex act alone."
  - Survival sex is counted (sex acts for food, shelter, etc.).

### 64B Human Trafficking, Involuntary Servitude
- **Crime against:** Person
- **Group:** A
- **Definition:** "The obtaining of person(s) through recruitment, harboring, transportation, or provision, and subjecting such persons by force, fraud, or coercion into involuntary servitude, peonage, debt bondage, or slavery (not to include commercial sex acts)."
- **Classification notes:**
  - The manual gives no explanatory text beyond the definition.

## Immigration Violations (30A - 30D)

The manual gives no category definition.

### 30A Illegal Entry into the United States (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "To attempt to enter the U.S. at any time or place other than as designated; or eludes examination/inspection by immigration officers."
- **Classification notes:**
  - The manual states "Immigration Violation Illegal Entry into the United States is a Crime Against Society."
  - The manual's note for this offense reads "Only federal LEA may report 30A Illegal Entry into the United States." <!-- VERIFY: unlike every other asterisked offense, the note for 30A names only federal agencies and omits tribal agencies, source line 1857 -->

### 30B False Citizenship (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "Falsely and willfully representing oneself to be a citizen of the United States."
- **Classification notes:**
  - Only federal and tribal law enforcement agencies may report 30B False Citizenship.

### 30C Smuggling Aliens (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "To knowingly assist, abet, or aid another person to enter, or try to enter, the United States illegally."
- **Classification notes:**
  - Only federal and tribal law enforcement agencies may report 30C Smuggling Aliens.

### 30D Re-entry after Deportation (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "The act of entering, attempting to enter, or being found in the United States after being removed, excluded, deported, or has departed the United States while an order of removal exclusion or deportation is outstanding." <!-- VERIFY: reproduced as printed; "removal exclusion or deportation" has no comma in the source, source line 1879 -->
- **Classification notes:**
  - Only federal and tribal law enforcement agencies may report 30D Re-entry after Deportation.

## Kidnapping/Abduction

### 100 Kidnapping/Abduction
- **Crime against:** Person
- **Group:** A
- **Definition:** "The unlawful seizure, transportation, and/or detention of a person against his/her will or of a minor without the consent of his/her custodial parent(s) or legal guardian."
- **Classification notes:**
  - Includes hostage and parental abduction situations.
  - This is the only Crime Against Person for which property information must be reported. The property segment is needed to report any ransom paid for the victim's release.
  - Victims: although the object of a kidnapping may be to obtain money or property, only the persons actually kidnapped, abducted, or detained against their will are reported as victims. Persons or organizations paying ransoms must not be counted as victims.
  - Data elements: if no ransom is paid, Data Element 14 (Type Property Loss/Etc.) must be reported as 1 = None.

## Larceny/Theft Offenses (23A - 23H)

- **Category definition:** "The unlawful taking, carrying, leading, or riding away of property from the possession or constructive possession of another person."
- **Category notes:**
  - Larceny and Theft mean the same thing in the UCR Program.
  - Local classifications such as grand theft, petty larceny, felony larceny, or misdemeanor larceny have no bearing: report one offense for each distinct operation of such larcenies, regardless of the value of the property stolen.
  - Multiple larceny types in one incident: report all types of Larceny/Theft involved, because these offenses are not inherent. Example: a factory-installed radio valued at $600 and a laptop computer valued at $1,500 are stolen from a motor vehicle in the same incident; report both Theft of Motor Vehicle Parts or Accessories (the radio) and Theft From Motor Vehicle (the laptop).
  - Motor Vehicle Theft is not part of the Larceny/Theft category; it is counted separately.
  - Not Larceny (each falls within another offense category): embezzlement, fraudulent conversion of entrusted property, conversion of goods lawfully possessed by a bailee, counterfeiting, obtaining money by false pretenses, larceny by check, larceny by bailee, and check fraud.
  - Data elements: enter the type of property that was the object of the theft in Data Element 15 (Property Description).

### 23A Pocket-picking
- **Crime against:** Property
- **Group:** A
- **Definition:** "The theft of articles from another person’s physical possession by stealth where the victim is not immediately aware a theft occurred."
- **Classification notes:**
  - If the offender manhandled the victim in any way or used force beyond simple jostling to overcome the victim's resistance, classify the offense as a Strong-Arm Robbery.
  - Includes removal of items such as wallets from women's purses and men's pockets; it usually occurs in a crowded area or on public transportation to disguise the activity.
  - A theft from a person in an unconscious state, including an individual who is drunk, is also classified as Pocket-picking.

### 23B Purse-snatching
- **Crime against:** Property
- **Group:** A
- **Definition:** "The grabbing or snatching of a purse, handbag, etc., from the physical possession of another person."
- **Classification notes:**
  - If the offender used more force than was actually necessary to snatch the purse from the grasp of the victim, or if the victim resists the theft in any way, classify the incident as a Strong-Arm Robbery.
  - Applies only when the victim has physical possession of the item (i.e., it is on the victim's person).
  - If the victim left a purse or other item of value unattended in a location open to the general public and the item was subsequently stolen, classify as 23D Theft From Building, 23F Theft From Motor Vehicle, or other appropriate Larceny category, not as 23B Purse-snatching.

### 23C Shoplifting
- **Crime against:** Property
- **Group:** A
- **Definition:** "The unlawful taking of goods or merchandise exposed for sale by a person (other than an employee)."
- **Classification notes:**
  - Assumes the offender had legal access to the premises, so no trespass or unlawful entry was involved.
  - Includes thefts of merchandise displayed as part of the stock in trade outside of buildings such as department stores, hardware stores, supermarkets, and fruit stands.

### 23D Theft From Building
- **Crime against:** Property
- **Group:** A
- **Definition:** "The unlawful taking of items from within a building which is either open to the general public or to which the offender has legal access."
- **Classification notes:**
  - A theft from a structure where the offender entered the structure illegally is reported as burglary.
  - Includes thefts from such places as churches, restaurants, schools, libraries, public buildings, and other public and professional offices during the hours when such facilities are open to the public.
  - Do not include Shoplifting or Thefts From Coin-Operated Machines or Devices within open buildings; classify those as the other specific larceny types.
  - Example: a person invited to another's home for a meal steals something from the home during the meal; classify as Theft From Building (the guest had every right to be in the home).

### 23E Theft From Coin-Operated Machine or Device
- **Crime against:** Property
- **Group:** A
- **Definition:** "The unlawful taking of items from a machine or device that is operated or activated by the use of coins."
- **Classification notes:**
  - Includes machines or devices that accept paper money as well as those which accept coins.
  - Examples: candy and food vending machines; telephone coin boxes; parking meters; pinball machines; or washers and dryers located in laundromats where no breaking or illegal entry of the building is involved.
  - If an offender breaks into a building or illegally enters a building and rifles a coin-operated machine for money and/or merchandise, classify as burglary.

### 23F Theft From Motor Vehicle (except Theft of Motor Vehicle Parts or Accessories)
- **Crime against:** Property
- **Group:** A
- **Definition:** "The unlawful taking of articles from a motor vehicle, locked or unlocked."
- **Classification notes:**
  - Includes thefts from automobiles, trucks, truck trailers, buses, motorcycles, motor homes, or other recreational vehicles, and from any area in the vehicle, e.g., the trunk, glove compartment, or other enclosure.
  - Items stolen in this type of theft are things such as cameras, suitcases, apparel, packages, etc., that are not an integral part of the vehicle. Items considered automobile accessories fall under Theft of Motor Vehicle Parts and Accessories.
  - When offenders steal both articles from the motor vehicle and motor vehicle parts and accessories, report both Theft From Motor Vehicle and Theft of Motor Vehicle Parts and Accessories, each with its corresponding property type/loss. Conversion of NIBRS data to SRS data will classify one type of larceny/theft based upon the higher loss value and combine the lesser with it.
  - Some state statutes interpret Thefts From Motor Vehicles as Burglaries; classify these offenses as larcenies for UCR purposes.
  - With a Motor Vehicle Theft: if a Theft From a Motor Vehicle occurs in conjunction with a Motor Vehicle Theft, the agency will most often report the incident as a Motor Vehicle Theft and record the stolen property within the appropriate property-type categories. If the reporting jurisdiction determines the real object of the theft was the contents rather than the vehicle, it may report two offenses: the Motor Vehicle Theft and the Theft From a Motor Vehicle.
  - Example: an offender steals an automobile with a coat in the back seat; report Motor Vehicle Theft and account for the coat as property stolen in connection with the automobile theft.
  - Example: a tractor-trailer (truck) containing a shipment of televisions is stolen; the agency could report two offenses if, in its judgment, the real object of the theft was the televisions (e.g., the truck was found abandoned and empty not far from the scene of the theft). In this situation the two offenses should also be classified as Cargo Theft.

### 23G Theft of Motor Vehicle Parts or Accessories
- **Crime against:** Property
- **Group:** A
- **Definition:** "The unlawful taking of any part or accessory affixed to the interior or exterior of a motor vehicle in a manner which would make the item an attachment of the vehicle or necessary for its operation."
- **Classification notes:**
  - Includes thefts of motors, transmissions, radios, heaters, hubcaps and wheel covers, manufacturers' emblems, license plates, side-view mirrors, siphoned gasoline, built-in DVD players, mounted GPS devices, catalytic converter, tires on car, etc.
  - If items stolen were not part of the vehicle and were only being transported in the vehicle when stolen, classify the offense as Theft From Motor Vehicle.

### 23H All Other Larceny
- **Crime against:** Property
- **Group:** A
- **Definition:** "All thefts which do not fit any of the Larceny/Theft or specific subcategories identified in UCR."
- **Classification notes:**
  - Includes thefts from fenced enclosures, boats (houseboats if used for recreational purposes), and airplanes.
  - Includes the illegal entry of a tent, tent trailer, or travel trailer used for recreational purposes, followed by a theft or attempted theft.
  - Examples of items stolen from areas in which the offender did not break into a structure: animals, lawnmowers, lawn furniture, hand tools, and farm and construction equipment.
  - Taking gasoline from a self-service gas station and leaving without paying is classified as All Other Larceny.

## Motor Vehicle Theft

### 240 Motor Vehicle Theft
- **Crime against:** Property
- **Group:** A
- **Definition:** "The theft of a motor vehicle."
- **Classification notes:**
  - Motor vehicle: "A motor vehicle is a self-propelled vehicle that runs on the surface of land and not on rails that is not proceeds of another crime and that fits one of the following descriptions:"
    - Automobiles: sedans, coupes, station wagons, convertibles, taxicabs, or other similar motor vehicles serving the primary purpose of transporting people. Also includes minivans (which primarily transport people); automobiles used as taxis; sport-utility vehicles, such as Explorers, Highlanders, 4Runners, Pathfinders, and Hummers; and automobile derivative vehicles, such as Ranchero, El Camino, Caballero, and Brat.
    - Buses: motor vehicles specifically designed (but not necessarily used) to transport groups of people on a commercial basis.
    - Recreational Vehicles: motor vehicles specifically designed (but not necessarily used) to transport people and provide them with temporary lodging for recreational purposes.
    - Trucks: motor vehicles specifically designed (but not necessarily used) to transport cargo on a commercial basis. Pickup trucks and pickup trucks with campers are classified as 37 = Trucks, as they meet the definition specifically designed, but not necessarily used, to transport cargo.
    - Other Motor Vehicles: other motorized vehicles, e.g., motorcycles, motor scooters, trail bikes, mopeds, snowmobiles, all-terrain vehicles, or golf carts whose primary purpose is to transport people.
  - Data elements: using the vehicle descriptions above, enter the type of motor vehicle in Data Element 15 (Property Description).
  - Full-size vans, both regular wheelbase and extended wheelbase, are classified as buses, recreational vehicles, or trucks depending upon their configuration: vans with rows of seats (buses), custom vans with temporary lodging accommodations (recreational vehicles), and work vans with primarily cargo areas (trucks).
  - Carjacking: report as 120 = Robbery, with the type of vehicle taken (automobile, truck, etc.) identified in the property description. Do not add 240 = Motor Vehicle Theft as an additional offense; the stolen motor vehicle is the proceeds of the robbery, not a separate, distinct operation. Data Element 18 (Number of Stolen Motor Vehicles) and Data Element 19 (Number of Recovered Motor Vehicles) are not used.
  - Vehicle taken from the garage of a house during a Burglary: report 220 = Burglary/Breaking & Entering and identify the type of vehicle taken in the property description. Do not add 240 = Motor Vehicle Theft as an additional offense; the stolen motor vehicle is the proceeds of the burglary, not a separate, distinct operation. Data Elements 18 and 19 are not used.
  - Joyriding: classify as Motor Vehicle Theft when persons not having lawful access take automobiles, even if the vehicles were later abandoned.
  - Do not include the taking of a vehicle for temporary use when prior authority has been granted or can be assumed, such as in family situations, or unauthorized use by chauffeurs and others having lawful access to the vehicle. Other Group A offenses may have occurred in these situations; for example, if a chauffeur steals a car entrusted to his care, report embezzlement.
  - Motor Vehicle Thefts do not include farm equipment (tractors, combines, etc.); that falls under a separate property description.

## Pornography/Obscene Material

### 370 Pornography/Obscene Material
- **Crime against:** Society
- **Group:** A
- **Definition:** "The violation of laws or ordinances prohibiting the manufacture, publishing (publication), distributing (distribution), sale, purchase, or possession of sexually explicit material deemed legally obscene."
- **Classification notes:**
  - Data elements: enter up to three of the types of activity (manufacturing, publishing, selling, buying, or possessing) in Data Element 12 (Type Criminal Activity/Gang Information).

## Prostitution Offenses (40A - 40C)

- **Category definition:** "To unlawfully engage in or promote sexual activities for anything of value."

### 40A Prostitution
- **Crime against:** Society
- **Group:** A
- **Definition:** "To engage in commercial sex acts for anything of value."
- **Classification notes:**
  - Involves prostitution by both males and females.

### 40B Assisting or Promoting Prostitution
- **Crime against:** Society
- **Group:** A
- **Definition:** "To solicit customers or transport persons for prostitution purposes; to own, manage, or operate a dwelling or other establishment for the purpose of providing a place where prostitution is performed; or to otherwise assist or promote prostitution."
- **Classification notes:**
  - The manual gives no explanatory text beyond the definition.

### 40C Purchasing Prostitution
- **Crime against:** Society
- **Group:** A
- **Definition:** "To purchase or trade anything of value for sex acts."
- **Classification notes:**
  - The manual gives no explanatory text beyond the definition.

## Robbery

### 120 Robbery
- **Crime against:** Property
- **Group:** A
- **Definition:** "The taking of anything of value from the control, custody, or care of another person by force or threat of force and/or by putting the victim in fear of immediate harm."
- **Classification notes:**
  - Robbery involves the offender taking or attempting to take something of value from a victim, usually the property owner or custodian, by the use of force or threat of force. The victim must be present.
  - Versus Extortion: if there is no direct confrontation and the victim is not in fear of immediate harm, report Extortion.
  - Versus Pocket-picking and Purse-snatching: direct confrontation occurs in those offenses, but force or threat of force is absent. If during a Purse-snatching or other such crime the offender uses force or threat of force to overcome the active resistance of the victim, classify the offense as Robbery.
  - Pretend or unseen weapons: cases involving pretend weapons, or in which the robber claims to possess a weapon but the victim does not see it, are classified as Robbery and the alleged weapon is reported. If an immediate on-view arrest proves there was no weapon, classify the offense as Robbery and report the weapon with the data value "None."
  - Assault is an element of robbery: do not report assault as a separate crime as long as the offender committed the assault in furtherance of the robbery. If the injury results in death, a homicide offense must also be reported.
  - Counting: as with all Crimes Against Property, report only one offense for each distinct operation of Robbery, regardless of the number of victims involved.
  - Victims: the victims of a Robbery include the persons and other entities (businesses, financial institutions, etc.) from whom property was taken or was attempted to be taken, and also the persons toward whom the robber(s) directed force or threat of force in perpetrating the offense. Example: in a bank robbery the primary victim is the financial institution, but the teller toward whom the robber pointed a gun and made a demand is also reported as a victim, as is any other person against whom the offender committed an assault during the Robbery.
  - Data elements: enter the type of weapon/force used (or threatened) in Data Element 13 (Type Weapon/Force Involved) and the resulting injury in Data Element 33 (Type Injury).

## Sex Offenses (11A - 11D)

- **Category definition:** "Any sexual act directed against another person, without the consent of the victim, including instances where the victim is incapable of giving consent."

### 11A Rape (except Statutory Rape)
- **Crime against:** Person
- **Group:** A
- **Definition:** "Penetration, no matter how slight, of the vagina or anus with any body part or object, or oral penetration by a sex organ of another person, or by a sex-related object. This definition also includes instance in which the victim is incapable of giving consent because of temporary or permanent mental or physical incapacity (include due to the influence of drugs or alcohol) or because of age. Physical resistance is not required on the part of the victim to demonstrate lack of consent." <!-- VERIFY: reproduced as printed; the source has "includes instance in which" and "(include due to the influence of drugs or alcohol)", source line 2227 -->
- **Classification notes:**
  - Classify the crime as Rape, regardless of the age or gender of the victim or offender, if the victim did not consent or if the victim was incapable of giving consent.
  - If the victim consented, the offender did not force or threaten the victim, and the victim was under the statutory age of consent, classify the crime as statutory rape.
  - Where several offenders rape one person, count one Rape (for one victim) and report separate offender information for each offender.

### 11B Sodomy (Recoded to 11A Rape for Reporting Purposes)
- **Crime against:** Person
- **Group:** A
- **Definition:** "Oral or anal sexual intercourse with another person, without the consent of the victim, including instances where the victim is unable to give consent because of his/her age or because of his/her temporary or permanent mental or physical incapacity."
- **Classification notes:**
  - If the offender both raped and sodomized the victim in one incident, report both offenses.
  - Recoding: "Sodomy will be recoded to 11A Rape for reporting purposes as of 2023, but it will be rejected starting in 2025."

### 11C Sexual Assault With An Object (Recoded to 11A Rape for Reporting Purposes)
- **Crime against:** Person
- **Group:** A
- **Definition:** "To use an object or instrument to unlawfully penetrate, however slightly, the genital or anal opening of the body of another person, without the consent of the victim, including instances where the victim is unable to give consent because of his/her age or because of his/her temporary or permanent mental or physical incapacity."
- **Classification notes:**
  - An "object" or "instrument" is anything used by the offender other than the offender's genitalia, e.g., a finger, bottle, handgun, stick.
  - Recoding: "Sexual Assault With An Object will be recoded to 11A Rape for reporting purposes as of 2023, but it will be rejected starting in 2025."

### 11D Criminal Sexual Contact
- **Crime against:** Person
- **Group:** A
- **Definition:** "The touching of the private body parts of another person for the purpose of sexual gratification, without the consent of the victim, including instances where the victim is unable to give consent because of his/her age or because of his/her temporary or permanent mental or physical incapacity."
- **Classification notes:**
  - The manual gives no explanatory text beyond the definition.
  - The 2023.0 manual's heading for this code is "11D Fondling"; see the note at the top of this file.

## Sex Offenses (36A - 36B, 360)

- **Category definition:** "Unlawful sexual intercourse."

### 36A Incest
- **Crime against:** Person
- **Group:** A
- **Definition:** "Nonforcible sexual intercourse between persons who are related to each other within the degrees wherein marriage is prohibited by law."
- **Classification notes:**
  - The manual gives no explanatory text beyond the definition.

### 36B Statutory Rape
- **Crime against:** Person
- **Group:** A
- **Definition:** "Nonforcible sexual intercourse with a person who is under the statutory age of consent."
- **Classification notes:**
  - There is no force or coercion used in Statutory Rape; the act is not an attack.
  - Classify an offense as Statutory Rape based on the state's Statutory Rape laws and the findings of the law enforcement investigation.

### 360 Failure to Register as a Sex Offender (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "To fail to register or keep current a registration as required by state and federal laws."
- **Classification notes:**
  - Only federal and tribal law enforcement agencies may report 360 Failure to Register as a Sex Offender.

## Stolen Property Offenses

### 280 Stolen Property Offenses
- **Crime against:** Property
- **Group:** A
- **Definition:** "Buying, receiving, possessing, selling, concealing, or transporting any property with the knowledge that it has been unlawfully taken, as by burglary, embezzlement, fraud, larceny, robbery, etc."
- **Classification notes:**
  - Data elements: enter at least one but no more than three types of activity (receiving, buying, selling, possessing, concealing, and/or transporting) in Data Element 12 (Type Criminal Activity/Gang Information).

## Treason

### 101 Treason (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "Whoever, owing allegiance to the United States, levies war against them or adheres to their enemies, giving them aid and comfort within the United States or elsewhere."
- **Classification notes:**
  - Only federal and tribal law enforcement agencies may report 101 Treason.

## Weapon Law Violations (520 - 526)

The manual gives no category definition.

### 520 Weapon Law Violations
- **Crime against:** Society
- **Group:** A
- **Definition:** "The violation of laws or ordinances prohibiting the manufacture, sale, purchase, transportation, possession, concealment, or use of firearms, cutting instruments, explosives, incendiary devices, or other deadly weapons."
- **Classification notes:**
  - Includes violations such as the manufacture, sale, or possession of deadly weapons; carrying deadly weapons, concealed or openly; using, manufacturing, etc., silencers; and furnishing deadly weapons to minors.
  - Data elements: enter the type of activity (manufacturing, buying, selling, transporting, possessing, concealing, or using) in Data Element 12 (Type Criminal Activity/Gang Information) and the type of weapon in Data Element 13 (Type Weapon/Force Involved).

### 521 Violation of National Firearms Act of 1934 (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "To manufacture, import, sell, purchase, transfer, possess, or transport in interstate commerce, a firearm knowing it has the characteristics or features of a short barreled rifle or shotgun, machine gun, silencer, destructive device, or any other weapon as defined at 26 USC § 5845(a) in violation of the provisions of the National Firearms Act (generally non-tax paid, unregistered)."
- **Classification notes:**
  - Only federal and tribal law enforcement agencies may report 521 Violation of National Firearms Act of 1934.

### 522 Weapons of Mass Destruction (federal and tribal agencies only)
- **Crime against:** Society
- **Group:** A
- **Definition:** "To knowingly violate the federal law prohibiting the unlawful use, attempted use, conspiracy to use, or use of interstate travel or facilities in furtherance of the use of a weapon of mass destruction as defined by federal law."
- **Classification notes:**
  - Only federal and tribal law enforcement agencies may report 522 Weapons of Mass Destruction.

### 526 Explosives (federal and tribal agencies only)
- **Crime against:** Society (section 2.4 states "Explosives is a Crime Against Society with Property."; the section 2.3 listing says Society)
- **Group:** A
- **Definition:** "To knowingly violate the federal law prohibiting the manufacture, importation, sale, purchases, transfer, possession, unlawful use, intra or interstate transportation, or improper storage of any chemical compound mixture the primary or common purpose of which is to function by explosion including explosive materials or any explosive bomb, rocket, grenade, missile, or similar device, or any incendiary bomb or grenade, fire bomb, or “Molotov cocktail”." <!-- VERIFY: reproduced as printed; the source has "purchases" and "any chemical compound mixture" without commas, source line 2356 -->
- **Classification notes:**
  - The offense should follow the same rules as Weapon Law Violations (520) but also contain a property segment.
  - Only federal and tribal law enforcement agencies may report 526 Explosives.

## Curfew/Loitering/Vagrancy Violations

### 90B Curfew/Loitering/Vagrancy Violations
- **Crime against:** not stated in the manual
- **Group:** B
- **Definition:** "The violation of a court order, regulation, ordinance, or law requiring the withdrawal of persons from the streets or other specified areas; prohibiting persons from remaining in an area or place in an idle or aimless manner; or prohibiting persons from going from place to place without a visible means of support."
- **Classification notes:**
  - Includes begging, vagabondage, and panhandling, etc.

## Disorderly Conduct

### 90C Disorderly Conduct
- **Crime against:** not stated in the manual
- **Group:** B
- **Definition:** "Any behavior that tends to disturb the public peace or decorum, scandalize the community, or shock the public sense of morality."
- **Classification notes:**
  - Includes affray (when not physical), blasphemy, profanity, obscene language, disturbing the peace, indecent exposure, loud music, and public nuisance.

## Driving Under the Influence

### 90D Driving Under the Influence
- **Crime against:** not stated in the manual
- **Group:** B
- **Definition:** "Driving or operating a motor vehicle or common carrier while mentally or physically impaired as the result of consuming an alcoholic beverage or using a drug or narcotic."
- **Classification notes:**
  - Includes driving while intoxicated and operating an airplane, boat, bus, streetcar, train, etc., while under the influence.

## Family Offenses, Nonviolent

### 90F Family Offenses, Nonviolent
- **Crime against:** not stated in the manual
- **Group:** B
- **Definition:** "Unlawful, nonviolent acts by a family member (or legal guardian) that threaten the physical, mental, or economic well-being or morals of another family member and that are not classifiable as other offenses such as assault, incest, and statutory rape."
- **Classification notes:**
  - Includes abandonment, desertion, neglect, nonsupport, nonviolent abuse, and nonviolent cruelty to other family members.
  - Also includes the nonpayment of court-ordered alimony (i.e., considered to be contempt of court) within the reporting jurisdiction.
  - Do not include the victims of these offenses taken into custody for their own protection.

## Liquor Law Violations

### 90G Liquor Law Violations (except Driving Under the Influence)
- **Crime against:** not stated in the manual
- **Group:** B
- **Definition:** "The violation of laws or ordinances prohibiting the manufacture, sale, purchase, transportation, possession, or use of alcoholic beverages."
- **Classification notes:**
  - Includes violation of laws/ordinances prohibiting the maintenance of unlawful drinking places; operating without a liquor license; underage drinking; furnishing liquor to a minor; bootlegging; operating a still; using a vehicle for the illegal transportation of liquor; etc.

## Trespass of Real Property

### 90J Trespass of Real Property
- **Crime against:** not stated in the manual
- **Group:** B
- **Definition:** "To unlawfully enter land, a dwelling, or other real property."
- **Classification notes:**
  - All Burglary offenses include the element of trespass. Trespassing, however, involves entry with no intent to commit a felony or theft.

## Bond Default

### 90K Bond Default (federal and tribal agencies only)
- **Crime against:** not stated in the manual
- **Group:** B
- **Definition:** "The failure to appear in court without a satisfactory excuse, after bond has been set."
- **Classification notes:**
  - The judge sets the bond and determines what is or is not a satisfactory excuse for failing to appear in court.
  - Only federal and tribal law enforcement agencies may report 90K Bond Default.
  - Name: section 2.4 heads this offense "90K Bond Default"; the section 2.3 offense listing and the section 2.5 lookup table call the 90K offense "Failure to Appear". <!-- VERIFY: the manual uses two names for 90K, source lines 2441, 2780 and 1071 -->

## Federal Resource Violations

### 90L Federal Resource Violations (federal and tribal agencies only)
- **Crime against:** not stated in the manual
- **Group:** B
- **Definition:** "To unlawfully and intentionally damage or destruct national resources including those protected under any Act intended to preserve or protect the national’s environmental, natural, cultural, or historically significant resources." <!-- VERIFY: reproduced as printed; the source has "the national’s environmental", source line 2453 -->
- **Classification notes:**
  - Only federal and tribal law enforcement agencies may report 90L Federal Resource Violations.

## Perjury

### 90M Perjury (federal and tribal agencies only)
- **Crime against:** not stated in the manual
- **Group:** B
- **Definition:** "To knowingly or intentionally communicate or certify an untruth through testimony, declaration, deposition, or certificate before a competent tribunal, officer, or person in which a law of the United States authorizes an oath to be administered."
- **Classification notes:**
  - Only federal and tribal law enforcement agencies may report 90M Perjury.

## All Other Offenses

### 90Z All Other Offenses
- **Crime against:** not stated in the manual
- **Group:** B
- **Definition:** "All crimes that are not Group A offenses and not included in one of the specifically named Group B crime categories listed previously."
- **Classification notes:**
  - Includes Offenses of General Applicability if the substantive offense is a Group A offense, unless it is an integral component of the Group A offense such as human trafficking.
  - Offenses of General Applicability: "Offenses of General Applicability are those offenses prefixed by Accessory Before/After the Fact, Aiding and Abetting, Assault to Commit, Conspiracy to Commit, Enticement, Facilitation of, Solicitation to Commit, Threat to Commit, or any other prefix identifying it as other than the substantive offense."
  - Generally, this category excludes traffic offenses. However, the vehicle-related offenses of Hit and Run (of a person) and Vehicular Manslaughter, along with Driving Under the Influence (a separate Group B offense), have their own categories.
  - Hit and Run (of a person) and Vehicular Manslaughter incidents could be Group A or Group B offenses depending on the circumstances of the incidents.
  - Driving Under the Influence offenses are classified as the Group B offense 90D = Driving Under the Influence.
